namespace OpcPlc.Aggregation;

using Opc.Ua;
using Opc.Ua.Server;
using System;
using System.Threading;
using System.Threading.Tasks;

/// <summary>Preserves uncertain Browse results across the SDK 2.0.2 dispatcher.</summary>
internal sealed class AggregationMasterNodeManager(
    IServerInternal server, ApplicationConfiguration configuration, ArrayOf<IAsyncNodeManagerFactory> factories)
    : MasterNodeManager(server, configuration, dynamicNamespaceUri: null, initialFactories: factories)
{
    // The dispatcher drops collected references on exceptions; a terminal marker preserves its filtering and paging.
    internal static readonly ReferenceDescription IncompleteBrowse = new();

    public override async ValueTask<(ArrayOf<BrowseResult> results, ArrayOf<DiagnosticInfo> diagnosticInfos)> BrowseAsync(
        OperationContext context, ViewDescription view, uint maxReferencesPerNode,
        ArrayOf<BrowseDescription> nodesToBrowse, CancellationToken cancellationToken)
    {
        var response = await base.BrowseAsync(
            context, view, maxReferencesPerNode, nodesToBrowse, cancellationToken).ConfigureAwait(false);
        CompleteBrowse(response.results);
        return response;
    }

    public override async ValueTask<(ArrayOf<BrowseResult> results, ArrayOf<DiagnosticInfo> diagnosticInfos)> BrowseNextAsync(
        OperationContext context, bool releaseContinuationPoints, ArrayOf<ByteString> continuationPoints,
        CancellationToken cancellationToken)
    {
        var response = await base.BrowseNextAsync(
            context, releaseContinuationPoints, continuationPoints, cancellationToken).ConfigureAwait(false);
        CompleteBrowse(response.results);
        return response;
    }

    private static void CompleteBrowse(ArrayOf<BrowseResult> results)
    {
        foreach (BrowseResult result in results)
        {
            if (result.References.Count == 0 || !ReferenceEquals(result.References[^1], IncompleteBrowse))
            {
                continue;
            }

            result.References = result.References.Span[..^1].ToArray();
            if (StatusCode.IsGood(result.StatusCode))
            {
                result.StatusCode = StatusCodes.UncertainNotAllNodesAvailable;
            }
        }
    }
}
