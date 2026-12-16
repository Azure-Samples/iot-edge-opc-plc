import datetime
import json
import tempfile
import unittest

from check_nuget_package_age import collect_packages, effective_published, evaluate

UTC = datetime.timezone.utc
MIN_AGE = datetime.timedelta(days=7)
PUBLISHED = datetime.datetime(2026, 12, 1, 10, 30, 15, 250000, tzinfo=UTC)


def package(owners, published=PUBLISHED):
    return {"id": "Contoso.Package", "version": "1.0.0", "owners": owners, "published": published}


class EvaluateTests(unittest.TestCase):
    def test_one_second_before_cutoff_is_too_new(self):
        status, available_at = evaluate(
            package(["contoso"]), PUBLISHED + MIN_AGE - datetime.timedelta(seconds=1), MIN_AGE, ["Microsoft"])
        self.assertEqual("too-new", status)
        self.assertEqual(PUBLISHED + MIN_AGE, available_at)

    def test_exactly_at_cutoff_is_ok(self):
        status, _ = evaluate(package(["contoso"]), PUBLISHED + MIN_AGE, MIN_AGE, ["Microsoft"])
        self.assertEqual("ok", status)

    def test_microsoft_co_owned_package_is_exempt_regardless_of_age(self):
        status, _ = evaluate(package(["aspnet", "microsoft"], published=None), PUBLISHED, MIN_AGE, ["Microsoft"])
        self.assertEqual("exempt", status)

    def test_owner_containing_microsoft_is_not_exempt(self):
        status, _ = evaluate(package(["MicrosoftFan"]), PUBLISHED, MIN_AGE, ["Microsoft"])
        self.assertEqual("too-new", status)


class EffectivePublishedTests(unittest.TestCase):
    def test_unlisted_placeholder_falls_back_to_created(self):
        self.assertEqual(
            datetime.datetime(2026, 11, 11, 14, 28, 44, 157000, tzinfo=UTC),
            effective_published("1900-01-01T00:00:00+00:00", "2026-11-11T14:28:44.157Z"))

    def test_uses_latest_of_published_and_created(self):
        self.assertEqual(
            datetime.datetime(2026, 12, 5, 8, 0, 0, tzinfo=UTC),
            effective_published("2026-12-05T08:00:00+00:00", "2026-12-01T08:00:00Z"))


class CollectPackagesTests(unittest.TestCase):
    def test_collects_only_packages_across_assets_files(self):
        with tempfile.TemporaryDirectory() as directory:
            first = f"{directory}/first.json"
            second = f"{directory}/second.json"
            with open(first, "w", encoding="utf-8") as file:
                json.dump({"libraries": {"Moq/4.21.0": {"type": "package"}, "opc-plc/1.0.0": {"type": "project"}}},
                          file)
            with open(second, "w", encoding="utf-8") as file:
                json.dump({"libraries": {"Moq/4.21.0": {"type": "package"}, "NUnit/5.0.0": {"type": "package"}}},
                          file)
            self.assertEqual({("Moq", "4.21.0"), ("NUnit", "5.0.0")}, collect_packages([first, second]))


if __name__ == "__main__":
    unittest.main()
