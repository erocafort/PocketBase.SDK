namespace PocketBase.SDK;

/// <summary>
/// HTTP connection settings shared by the SDK: one connection pool reused by every standalone client
/// (<see cref="PocketBaseClient.Create"/>) and the primary handler used by the DI registration.
/// </summary>
public static class PocketBaseHttp
{
    /// <summary>
    /// How long a pooled connection is reused before it is recycled, so DNS changes are picked up
    /// (same value as the <c>IHttpClientFactory</c> default handler lifetime).
    /// </summary>
    public static readonly TimeSpan PooledConnectionLifetime = TimeSpan.FromMinutes(2);

    private static readonly Lazy<HttpClient> Shared = new(() => new HttpClient(CreateHandler(), disposeHandler: false), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// The process-wide <see cref="HttpClient"/> used by <see cref="PocketBaseClient.Create"/> when no client is given.
    /// Never dispose it.
    /// </summary>
    internal static HttpClient SharedClient => Shared.Value;

    /// <summary>
    /// Creates the recommended primary handler: a <see cref="SocketsHttpHandler"/> whose pooled connections are
    /// recycled every <see cref="PooledConnectionLifetime"/> (where supported; otherwise the platform default handler).
    /// </summary>
    public static HttpMessageHandler CreateHandler()
    {
        if (!SocketsHttpHandler.IsSupported) return new HttpClientHandler();

        return new SocketsHttpHandler { PooledConnectionLifetime = PooledConnectionLifetime };
    }
}
