namespace OpcPlc;

using System.Threading.Tasks;

public static class Program
{
    public static OpcPlcServer OpcPlcServer { get; private set; }

    /// <summary>
    /// Entry point of the app.
    /// </summary>
    public static async Task Main(string[] args)
    {
        OpcPlcServer = new OpcPlcServer();

        // Start OPC UA server.
        await OpcPlcServer.StartAsync(args).ConfigureAwait(false);
    }
}
