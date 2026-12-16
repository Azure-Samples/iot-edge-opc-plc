#!/usr/bin/env python3
"""Fails when a restored NuGet package version is younger than the minimum package age.

Every package version must have been published at least --min-age-days ago, measured to the second.
Packages owned by Microsoft on nuget.org are exempt.

The check restores the solution for each configuration (Debug and Release reference different packages),
collects every direct and transitive package from the project.assets.json files and looks up each version on
nuget.org.
"""

import argparse
import concurrent.futures
import datetime
import gzip
import json
import os
import pathlib
import subprocess
import sys
import time
import urllib.parse
import urllib.request

SERVICE_INDEX = "https://api.nuget.org/v3/index.json"
# nuget.org reports this published date for unlisted versions.
UNLISTED_YEAR = 1900


def parse_timestamp(value):
    if not value:
        return None
    timestamp = datetime.datetime.fromisoformat(value.replace("Z", "+00:00"))
    if timestamp.tzinfo is None:
        timestamp = timestamp.replace(tzinfo=datetime.timezone.utc)
    return timestamp.astimezone(datetime.timezone.utc)


def effective_published(published, created):
    """Returns the latest real publish time, ignoring the placeholder date of unlisted versions."""
    candidates = [t for t in (parse_timestamp(published), parse_timestamp(created)) if t and t.year > UNLISTED_YEAR]
    return max(candidates) if candidates else None


def is_exempt(owners, exempt_owners):
    exempt = {owner.casefold() for owner in exempt_owners}
    return any(owner.casefold() in exempt for owner in owners)


def evaluate(package, now, min_age, exempt_owners):
    """Returns (status, available_at) where status is 'exempt', 'ok' or 'too-new'."""
    if is_exempt(package["owners"], exempt_owners):
        return "exempt", None
    available_at = package["published"] + min_age
    return ("too-new" if now < available_at else "ok"), available_at


def collect_packages(assets_files):
    packages = set()
    for assets_file in assets_files:
        libraries = json.loads(pathlib.Path(assets_file).read_text(encoding="utf-8"))["libraries"]
        for key, library in libraries.items():
            if library.get("type") == "package":
                package_id, version = key.split("/", 1)
                packages.add((package_id, version))
    return packages


def restore(solution, configurations):
    root = pathlib.Path(solution).resolve().parent
    packages = set()
    for configuration in configurations:
        print(f"Restoring {solution} ({configuration})", flush=True)
        subprocess.run(["dotnet", "restore", solution, f"-p:Configuration={configuration}"], check=True)
        packages |= collect_packages(root.glob("**/obj/project.assets.json"))
    return packages


def get_json(url, retries=4):
    for attempt in range(retries):
        try:
            request = urllib.request.Request(url, headers={"Accept-Encoding": "gzip"})
            with urllib.request.urlopen(request, timeout=60) as response:
                body = response.read()
                if response.headers.get("Content-Encoding") == "gzip":
                    body = gzip.decompress(body)
                return json.loads(body)
        except urllib.error.HTTPError as error:
            if error.code == 404 or attempt == retries - 1:
                raise
        except (urllib.error.URLError, TimeoutError):
            if attempt == retries - 1:
                raise
        time.sleep(2 ** attempt)
    raise AssertionError("unreachable")


def resource(index, resource_type):
    return next(r["@id"] for r in index["resources"] if r["@type"] == resource_type)


def lookup(package_id, version, registration_base, search_url, exempt_owners):
    query = urllib.parse.urlencode(
        {"q": f"packageid:{package_id}", "prerelease": "true", "semVerLevel": "2.0.0", "take": 1})
    results = get_json(f"{search_url}?{query}")["data"]
    owners = results[0].get("owners", []) if results else []
    if isinstance(owners, str):
        owners = [owners]
    package = {"id": package_id, "version": version, "owners": owners, "published": None}
    if not is_exempt(owners, exempt_owners):
        leaf = get_json(f"{registration_base}{package_id.lower()}/{version.lower()}.json")
        catalog = get_json(leaf["catalogEntry"])
        package["published"] = effective_published(leaf.get("published"), catalog.get("created"))
    return package


def format_time(timestamp):
    return timestamp.strftime("%Y-%m-%d %H:%M:%S UTC")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--solution", default="opcplc.sln")
    parser.add_argument("--configurations", nargs="+", default=["Debug", "Release"])
    parser.add_argument("--min-age-days", type=int, default=7)
    parser.add_argument("--exempt-owner", action="append", default=None,
                        help="nuget.org owner whose packages are exempt (default: Microsoft)")
    args = parser.parse_args()
    exempt_owners = args.exempt_owner or ["Microsoft"]
    min_age = datetime.timedelta(days=args.min_age_days)

    packages = sorted(restore(args.solution, args.configurations))
    index = get_json(SERVICE_INDEX)
    registration_base = resource(index, "RegistrationsBaseUrl/3.6.0")
    search_url = resource(index, "SearchQueryService/3.5.0")

    errors = []
    results = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=8) as executor:
        futures = {executor.submit(lookup, i, v, registration_base, search_url, exempt_owners): (i, v)
                   for i, v in packages}
        for future in concurrent.futures.as_completed(futures):
            package_id, version = futures[future]
            try:
                results.append(future.result())
            except Exception as error:  # Report every package that cannot be verified, then fail.
                errors.append(f"{package_id} {version}: cannot verify on nuget.org ({error})")

    now = datetime.datetime.now(datetime.timezone.utc)
    too_new = []
    for package in sorted(results, key=lambda p: p["id"].lower()):
        exempt = is_exempt(package["owners"], exempt_owners)
        if package["published"] is None and not exempt:
            errors.append(f"{package['id']} {package['version']}: no publish date on nuget.org")
            continue
        status, available_at = evaluate(package, now, min_age, exempt_owners)
        published = format_time(package["published"]) if package["published"] else "not checked"
        print(f"{status:8} {package['id']} {package['version']} (published {published}, "
              f"owners: {', '.join(package['owners']) or 'none'})")
        if status == "too-new":
            too_new.append((package, available_at))

    lines = [f"Checked {len(packages)} packages at {format_time(now)}: minimum age {args.min_age_days} days, "
             f"packages owned by {', '.join(exempt_owners)} are exempt."]
    for package, available_at in too_new:
        message = (f"{package['id']} {package['version']} was published {format_time(package['published'])} and is "
                   f"younger than {args.min_age_days} days until {format_time(available_at)}.")
        errors.append(message)
    for error in errors:
        print(f"::error title=NuGet package age::{error}")
    lines += [f"- {error}" for error in errors] or ["All packages are old enough or exempt."]

    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as file:
            file.write("## NuGet package age\n\n" + "\n".join(lines) + "\n")
    print("\n".join(lines))
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
