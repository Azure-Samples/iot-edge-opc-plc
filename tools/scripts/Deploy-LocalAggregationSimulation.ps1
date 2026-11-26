#requires -Version 7.5

<#
.SYNOPSIS
    Builds and deploys the aggregation simulator into an isolated namespace of an existing WSL k3d cluster.
.EXAMPLE
    .\tools\scripts\Deploy-LocalAggregationSimulation.ps1 -Namespace opcplc-aggregation -ClusterName aio-local -WslDistribution Ubuntu
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[a-z0-9]([-a-z0-9]*[a-z0-9])?$')]
    [string]$Namespace,
    [Parameter(Mandatory)]
    [ValidatePattern('^[a-z0-9]([-a-z0-9]*[a-z0-9])?$')]
    [string]$ClusterName,
    [Parameter(Mandatory)]
    [string]$WslDistribution
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$context = "k3d-$ClusterName"
$name = 'opcplc-aggregation'
if ($Namespace -in @('default', 'kube-system', 'aio-brokers', 'azure-iot-operations')) {
    throw 'Choose a separate namespace for the aggregation simulator.'
}
$changes = & git -C $repo status --porcelain
if ($LASTEXITCODE -ne 0 -or $changes) {
    throw 'Commit the local review changes before building the deployment image.'
}
$version = (& git -C $repo rev-parse --short=12 HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Cannot determine the local commit.' }
$image = "${name}:$version"

$nodesJson = & kubectl --context $context get nodes -o json
if ($LASTEXITCODE -ne 0) { throw "Cannot reach local cluster $context." }
$nodes = $nodesJson | ConvertFrom-Json
if (@($nodes.items).Count -eq 0 -or @($nodes.items | Where-Object { $_.metadata.name -notlike "k3d-$ClusterName-*" }).Count) {
    throw 'The target context does not identify the expected k3d nodes.'
}
$namespaceJson = & kubectl --context $context get namespace $Namespace --ignore-not-found -o json
if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect the target namespace.' }
if ($namespaceJson) {
    $existing = $namespaceJson | ConvertFrom-Json
    if ($existing.metadata.labels.'app.kubernetes.io/part-of' -ne $name) {
        throw 'The target namespace already exists and does not belong to this simulator.'
    }
}

$output = Join-Path $repo 'src\bin\aggregation'
$publish = Join-Path $output 'publish'
$archive = Join-Path $output "$version.tar.gz"
& dotnet publish (Join-Path $repo 'src\opc-plc.csproj') -c Release -r linux-x64 --self-contained false `
    --output $publish -t:PublishContainer "-p:ContainerRepository=$name" "-p:ContainerImageTag=$version" `
    "-p:ContainerArchiveOutputPath=$archive"
if ($LASTEXITCODE -ne 0) { throw 'PLC image build failed.' }
$linuxArchive = & wsl.exe -d $WslDistribution --exec wslpath -a $archive
if ($LASTEXITCODE -ne 0 -or -not $linuxArchive) { throw 'Cannot resolve the image archive inside WSL.' }
$linuxArchive = $linuxArchive.Trim()
& wsl.exe -d $WslDistribution --exec k3d image import $linuxArchive --cluster $ClusterName
if ($LASTEXITCODE -ne 0) { throw 'Image import failed; no workload has been changed.' }

$labels = @{ 'app.kubernetes.io/name' = $name; 'app.kubernetes.io/part-of' = $name }
$resources = @{
    apiVersion = 'v1'
    kind = 'List'
    items = @(
        @{
            apiVersion = 'v1'
            kind = 'Namespace'
            metadata = @{ name = $Namespace; labels = $labels }
        },
        @{
            apiVersion = 'apps/v1'
            kind = 'Deployment'
            metadata = @{ name = $name; namespace = $Namespace; labels = $labels }
            spec = @{
                replicas = 1
                selector = @{ matchLabels = $labels }
                template = @{
                    metadata = @{ labels = $labels; annotations = @{ 'opcplc/commit' = $version } }
                    spec = @{
                        containers = @(@{
                            name = $name
                            image = $image
                            imagePullPolicy = 'Never'
                            args = @('--aggregation', '--autoaccept', '--unsecuretransport',
                                "--plchostname=$name.$Namespace.svc.cluster.local")
                            ports = @(@{ name = 'opcua'; containerPort = 50000 })
                            readinessProbe = @{
                                tcpSocket = @{ port = 'opcua' }
                                periodSeconds = 2
                            }
                            resources = @{
                                requests = @{ cpu = '100m'; memory = '128Mi' }
                                limits = @{ cpu = '1'; memory = '512Mi' }
                            }
                        })
                    }
                }
            }
        },
        @{
            apiVersion = 'v1'
            kind = 'Service'
            metadata = @{ name = $name; namespace = $Namespace; labels = $labels }
            spec = @{
                selector = $labels
                ports = @(@{ name = 'opcua'; port = 50000; targetPort = 'opcua' })
            }
        }
    )
}
$resources | ConvertTo-Json -Depth 20 | & kubectl --context $context apply -f -
if ($LASTEXITCODE -ne 0) { throw 'Failed to apply simulator resources.' }
& kubectl --context $context -n $Namespace rollout status "deployment/$name" --timeout=180s
if ($LASTEXITCODE -ne 0) { throw 'The simulator did not become ready.' }

$podsJson = & kubectl --context $context -n $Namespace get pods -l "app.kubernetes.io/name=$name" -o json
if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect the running pod.' }
$pod = ($podsJson | ConvertFrom-Json).items |
    Where-Object { $_.spec.containers[0].image -eq $image -and $_.status.containerStatuses[0].ready } |
    Select-Object -First 1
if (-not $pod) { throw 'No ready pod runs the expected image.' }
$containerId = $pod.status.containerStatuses[0].containerID -replace '^containerd://', ''
$inspectionJson = & wsl.exe -d $WslDistribution --exec docker exec $pod.spec.nodeName crictl inspect $containerId
if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect the running container.' }
$root = ($inspectionJson | ConvertFrom-Json).info.runtimeSpec.root.path
if (-not $root.StartsWith('/')) {
    $root = "/run/k3s/containerd/io.containerd.runtime.v2.task/k8s.io/$containerId/$root"
}
$remoteHash = & wsl.exe -d $WslDistribution --exec docker exec $pod.spec.nodeName sha256sum "$root/app/opcplc.dll"
if ($LASTEXITCODE -ne 0) { throw 'Cannot hash the running PLC assembly.' }
$expectedHash = (Get-FileHash (Join-Path $publish 'opcplc.dll') -Algorithm SHA256).Hash
if (($remoteHash -split '\s+')[0] -ne $expectedHash) {
    throw 'The running assembly does not match the local build.'
}
Write-Host "Verified pod: $($pod.metadata.name)"
Write-Host "Image: $image"
Write-Host "Assembly SHA256: $expectedHash"
Write-Host "Endpoint: opc.tcp://$name.$Namespace.svc.cluster.local`:50000"
