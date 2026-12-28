using Adminbot.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;

/// <summary>
/// In-process fake 3x-ui panel that models the traffic and enable semantics proven from upstream
/// MHSanaei/3x-ui v3.7.0 source.
/// </summary>
/// <remarks>
/// <para>
/// The model deliberately reproduces upstream's most surprising behaviours so the provisional saga cannot be designed
/// around a convenient fiction:
/// <list type="bullet">
/// <item>the counter endpoint binds only <c>upload</c>/<c>download</c>, so a body spelled <c>up</c>/<c>down</c> writes
/// zeros (matching the silent-data-loss hazard that previously wiped customer usage on a link change);</item>
/// <item>traffic reads raise <c>up</c>/<c>down</c> to the maximum of the shared row and any master-pushed global row, so
/// a counter write cannot clear pushed usage;</item>
/// <item>the official reset zeroes the shared row and deletes every global and per-inbound node row;</item>
/// <item><b>the reset only force-enables and only re-admits the runtime user when the client was disabled when the reset
/// ran</b>, mirroring <c>if !rec.Enable</c> in <c>ClientService.ResetTrafficByEmail</c> and <c>if !traffic.Enable</c> in
/// <c>InboundService.resetClientTrafficLocked</c>.</item>
/// </list>
/// </para>
/// <para>
/// The panel is not a panel emulator and serves only the endpoints these tests exercise. The
/// <see cref="RuntimeAddUserCount" /> and <see cref="RuntimeRemoveUserCount" /> counters exist so a test can assert that
/// a mutation did not re-admit a credential, which is the property the finalization saga is built on.
/// </para>
/// </remarks>
internal sealed class FakeUpstreamPanel : IAsyncDisposable
{
    // These tests spin up real in-process Kestrel listeners. xUnit runs test classes in parallel by default, so without
    // a shared gate several fake panels can compete for loopback/socket/thread-pool resources on smaller CI runners.
    // One active fake panel at a time keeps the integration fixture deterministic without serializing unrelated tests.
    private static readonly SemaphoreSlim InstanceGate = new(1, 1);

    private readonly object _sync = new();
    private readonly Dictionary<string, JObject> _clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<JObject>> _globalTraffic = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<int, List<JObject>>> _nodeTraffic = new(StringComparer.OrdinalIgnoreCase);

    private WebApplication? _app;
    private bool _ownsInstanceGate;

    /// <summary>Gets the loopback base URL the fake panel listens on.</summary>
    public string Url { get; private set; } = string.Empty;

    /// <summary>Gets connection settings pointing at this fake panel.</summary>
    public ServerInfo ServerInfo { get; private set; } = new();

    /// <summary>Gets the raw body of the most recent request that carried one.</summary>
    public string? LastRawBody { get; private set; }

    /// <summary>Gets the number of reset requests observed.</summary>
    public int ResetRequestCount { get; private set; }

    /// <summary>Gets the number of client updates observed.</summary>
    public int UpdateRequestCount { get; private set; }

    /// <summary>Gets the number of counter writes observed.</summary>
    public int CounterWriteRequestCount { get; private set; }
    /// <summary>Total POST attempts, including unsupported create calls, for read-only/no-duplicate assertions.</summary>
    public int TotalPostCount { get; private set; }
    /// <summary>Test-only transport outage for GET requests; mutations and stored client state are untouched.</summary>
    public bool FailReads { get; set; }
    /// <summary>Test-only ambiguous update: commit the payload but answer 503, requiring GET-only recovery.</summary>
    public bool FailUpdateAfterCommit { get; set; }
    /// <summary>Responds with a gateway timeout before committing the next update; replaces real-time waits in restart tests.</summary>
    public bool DelayNextUpdate { get; set; }

    /// <summary>One request retained by the fake gateway even after the caller loses its HTTP response.</summary>
    private (string Email, JObject Payload)? _pendingUpdate;

    /// <summary>Counts client detail and list requests independently of mutation attempts.</summary>
    public int ReadCount { get; private set; }

    /// <summary>Exposes the original update to subsequent GETs without a second HTTP request from the caller.</summary>
    /// <remarks>Shares the same locked mutation interpreter as the normal immediate response path.</remarks>
    /// <exception cref="InvalidOperationException">No timed-out update is pending.</exception>
    /// <example><code>panel.CommitDelayedUpdate();</code></example>
    public void CommitDelayedUpdate()
    {
        lock (_sync)
        {
            var delayed = _pendingUpdate ?? throw new InvalidOperationException("No delayed update.");
            _pendingUpdate = null;
            ApplyClientUpdate(delayed.Email, delayed.Payload);
        }
    }

    /// <summary>Optional synthetic race hook after a traffic observation; used only to test live configuration changes.</summary>
    public Action? AfterTrafficRead { get; set; }

    /// <summary>Simulates purchased usage accruing after panel success but before settlement retry.</summary>
    /// <param name="email">Existing fake client's exact email.</param><param name="up">Nonnegative uploaded bytes.</param>
    /// <param name="down">Nonnegative downloaded bytes.</param>
    public void SetSharedTraffic(string email, long up, long down)
    { lock (_sync) { _clients[email]["up"] = up; _clients[email]["down"] = down; } }

    /// <summary>
    /// Gets the number of times a request changed a client's enable flag.
    /// </summary>
    /// <remarks>
    /// A finalization saga that never disables the client expects at most one enable transition, and expects none at all
    /// when the client was already enabled.
    /// </remarks>
    public int EnableMutationCount { get; private set; }

    /// <summary>Gets the number of runtime <c>AddUser</c> admissions the panel would have performed.</summary>
    public int RuntimeAddUserCount { get; private set; }

    /// <summary>Gets the number of runtime <c>RemoveUser</c> admissions the panel would have performed.</summary>
    public int RuntimeRemoveUserCount { get; private set; }

    /// <summary>
    /// Gets or sets whether a client update applies every field except the admission flag.
    /// </summary>
    /// <remarks>
    /// This reproduces the production symptom the renewal activation step exists for: the panel answers the renewal
    /// update successfully and stores the new quota and expiry, but the client stays disabled, so paying for a renewal
    /// does not restore service. The switch is opt-in and defaults to <c>false</c>, so every other test keeps the
    /// ordinary 3x-ui behavior where an update carrying <c>enable = true</c> does admit the client.
    /// </remarks>
    public bool IgnoreClientEnableWrites { get; set; }

    /// <summary>Starts the fake panel on an ephemeral loopback port.</summary>
    /// <returns>The started panel.</returns>
    public static async Task<FakeUpstreamPanel> StartAsync()
    {
        await InstanceGate.WaitAsync();
        var panel = new FakeUpstreamPanel { _ownsInstanceGate = true };
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            app.Run(async context => await panel.HandleAsync(context));
            await app.StartAsync();
            panel._app = app;
            panel.Url = app.Urls.Single();
            panel.ServerInfo = new ServerInfo { Url = panel.Url, ApiToken = "test-only" };
            return panel;
        }
        catch
        {
            panel.ReleaseInstanceGate();
            throw;
        }
    }

    /// <summary>Seeds a client's shared traffic row and client configuration.</summary>
    /// <param name="email">Client email, the stable key of the shared traffic row.</param>
    /// <param name="up">Initial uploaded bytes.</param>
    /// <param name="down">Initial downloaded bytes.</param>
    /// <param name="enable">Initial enable flag.</param>
    public void SeedClient(string email, long up, long down, bool enable = true)
    {
        lock (_sync)
        {
            _clients[email] = new JObject
            {
                ["id"] = 1,
                ["email"] = email,
                ["up"] = up,
                ["down"] = down,
                ["enable"] = enable,
                ["totalGB"] = 0,
                ["expiryTime"] = 0,
                ["uuid"] = string.Empty,
                ["subId"] = email
            };
        }
    }

    /// <summary>Sets the identity fields that must survive finalization.</summary>
    /// <param name="email">Client email.</param>
    /// <param name="uuid">Client UUID that the existing subscription link embeds.</param>
    /// <param name="subId">Client subscription id.</param>
    public void SetClientIdentity(string email, string uuid, string subId)
    {
        lock (_sync)
        {
            _clients[email]["uuid"] = uuid;
            _clients[email]["subId"] = subId;
        }
    }

    /// <summary>When true, the fake detail endpoint cannot return any client evidence.</summary>
    public bool HideClientDetail { get; set; }

    /// <summary>Seeds authenticated client ownership metadata for a historical read-back test.</summary>
    /// <param name="email">Synthetic panel client key.</param>
    /// <param name="customer">Synthetic Telegram owner id returned by the fake panel.</param>
    /// <param name="comment">Private synthetic metadata JSON returned by the fake panel.</param>
    public void SetClientProvenance(string email, long customer, string comment)
    {
        lock (_sync)
        {
            _clients[email]["tgId"] = customer;
            _clients[email]["comment"] = comment;
        }
    }

    /// <summary>Sets the quota and expiry a client currently carries.</summary>
    /// <param name="email">Client email.</param>
    /// <param name="totalGb">Absolute quota in bytes currently configured on the client.</param>
    /// <param name="expiryTimeMs">Absolute expiry in Unix milliseconds, or <c>0</c> for lifetime.</param>
    public void SetClientQuota(string email, long totalGb, long expiryTimeMs)
    {
        lock (_sync)
        {
            _clients[email]["totalGB"] = totalGb;
            _clients[email]["expiryTime"] = expiryTimeMs;
        }
    }

    /// <summary>Records the inbounds a client is attached to, mirroring upstream per-inbound fanout.</summary>
    /// <param name="email">Client email.</param>
    /// <param name="inboundIds">Inbound ids the client is attached to.</param>
    public void AttachInbounds(string email, params int[] inboundIds)
    {
        lock (_sync)
        {
            var ids = inboundIds.Select(value => (long)value).ToArray();
            _clients[email]["inboundIds"] = new JArray(ids);
        }
    }

    /// <summary>Adds a master-pushed global traffic row that overrides a counter write.</summary>
    /// <param name="email">Client email.</param>
    /// <param name="up">Uploaded bytes reported by the parent panel.</param>
    /// <param name="down">Downloaded bytes reported by the parent panel.</param>
    public void PushGlobalTraffic(string email, long up, long down)
    {
        lock (_sync)
        {
            if (!_globalTraffic.TryGetValue(email, out var rows))
                _globalTraffic[email] = rows = new List<JObject>();
            rows.Add(new JObject { ["up"] = up, ["down"] = down });
        }
    }

    /// <summary>Adds a per-inbound node traffic row.</summary>
    /// <param name="email">Client email.</param>
    /// <param name="inboundId">Inbound the node accounting belongs to.</param>
    /// <param name="up">Uploaded bytes recorded on the node.</param>
    /// <param name="down">Downloaded bytes recorded on the node.</param>
    public void PushNodeTraffic(string email, int inboundId, long up, long down)
    {
        lock (_sync)
        {
            if (!_nodeTraffic.TryGetValue(email, out var byInbound))
                _nodeTraffic[email] = byInbound = new Dictionary<int, List<JObject>>();
            if (!byInbound.TryGetValue(inboundId, out var rows))
                byInbound[inboundId] = rows = new List<JObject>();
            rows.Add(new JObject { ["up"] = up, ["down"] = down });
        }
    }

    /// <summary>Simulates the customer consuming transfer, which the periodic traffic poll would report.</summary>
    /// <param name="email">Client email.</param>
    /// <param name="up">Uploaded bytes to add.</param>
    /// <param name="down">Downloaded bytes to add.</param>
    /// <remarks>
    /// Used to model a customer who is still actively using the provisional account while finalization runs, so a test
    /// can prove which intermediate states could expose usable service.
    /// </remarks>
    public void ConsumeTraffic(string email, long up, long down)
    {
        lock (_sync)
        {
            _clients[email]["up"] = _clients[email]["up"]!.Value<long>() + up;
            _clients[email]["down"] = _clients[email]["down"]!.Value<long>() + down;
        }
    }

    /// <summary>Overwrites a client's recorded usage counters.</summary>
    /// <param name="email">Client email.</param>
    /// <param name="up">Absolute uploaded bytes to record.</param>
    /// <param name="down">Absolute downloaded bytes to record.</param>
    /// <remarks>
    /// Used to model a panel state a saga resumes into, such as a reset that was applied before the process crashed.
    /// </remarks>
    public void SetUsage(string email, long up, long down)
    {
        lock (_sync)
        {
            _clients[email]["up"] = up;
            _clients[email]["down"] = down;
        }
    }

    /// <summary>Reads the shared traffic row for a client.</summary>
    /// <param name="email">Client email.</param>
    /// <returns>The shared traffic row.</returns>
    public JObject ReadTraffic(string email)
    {
        lock (_sync)
            return (JObject)_clients[email].DeepClone();
    }

    /// <summary>Reads the full client record for a client.</summary>
    /// <param name="email">Client email.</param>
    /// <returns>The stored client record.</returns>
    public JObject ReadClient(string email)
    {
        lock (_sync)
            return (JObject)_clients[email].DeepClone();
    }

    /// <summary>Reads the master-pushed global traffic rows for a client.</summary>
    /// <param name="email">Client email.</param>
    /// <returns>Global traffic rows; empty when none exist.</returns>
    public IReadOnlyList<JObject> GlobalTrafficRows(string email)
    {
        lock (_sync)
            return _globalTraffic.TryGetValue(email, out var rows) ? rows.ToArray() : Array.Empty<JObject>();
    }

    /// <summary>Reads node traffic rows keyed by inbound for a client.</summary>
    /// <param name="email">Client email.</param>
    /// <returns>Per-inbound node rows; missing inbounds map to an empty list.</returns>
    public IReadOnlyDictionary<int, IReadOnlyList<JObject>> NodeTrafficRowsForAllInbounds(string email)
    {
        lock (_sync)
        {
            var result = new Dictionary<int, IReadOnlyList<JObject>>();
            if (!_nodeTraffic.TryGetValue(email, out var byInbound))
                return result;

            foreach (var pair in byInbound)
                result[pair.Key] = pair.Value.ToArray();

            return result;
        }
    }

    /// <summary>Applies the received wire fields, including lost acknowledgements and simulated delayed commits.</summary>
    /// <param name="email">Exact fake panel address from the update route.</param>
    /// <param name="payload">Submitted JSON, not reconstructed from an expected result.</param>
    /// <remarks>The caller holds the fake panel lock. An ordinary client update must not reset usage counters.</remarks>
    /// <example><code>ApplyClientUpdate(email, payload);</code></example>
    private void ApplyClientUpdate(string email, JObject payload)
    {
        var wasEnabled = _clients[email]["enable"]!.Value<bool>();
        foreach (var property in payload.Properties())
        {
            // The panel's client-update contract never carries usage counters; those live in
            // client_traffics and are written only by the traffic endpoints. Modeling that keeps a stale
            // read-back value in the update payload from clobbering the counters.
            if (string.Equals(property.Name, "up", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(property.Name, "down", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // When enable writes are ignored the envelope is still accepted and every other field is applied,
            // which models a panel that keeps a depleted client disabled across a renewal update.
            if (IgnoreClientEnableWrites &&
                string.Equals(property.Name, "enable", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // `id` is the protocol UUID in the update contract, not the numeric record id.
            if (string.Equals(property.Name, "id", StringComparison.OrdinalIgnoreCase))
            {
                _clients[email]["uuid"] = property.Value.DeepClone();
                continue;
            }

            _clients[email][property.Name] = property.Value.DeepClone();
        }

        var isEnabled = _clients[email]["enable"]!.Value<bool>();
        if (wasEnabled != isEnabled)
        {
            EnableMutationCount++;
            if (isEnabled)
                RuntimeAddUserCount++;
            else
                RuntimeRemoveUserCount++;
        }
    }

    /// <summary>Dispatches one fake panel request.</summary>
    /// <param name="context">Request being served.</param>
    /// <returns>A task that completes when the response has been written.</returns>
    /// <remarks>Delayed mode fails the original POST with HTTP 504 while holding its exact payload for a later commit.</remarks>
    private async Task HandleAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        if (context.Request.Method == "GET" && (path.Contains("/get/") || path.Contains("/list")))
            ReadCount++;
        if (context.Request.Method == "GET" && FailReads)
        { context.Response.StatusCode = 503; return; }
        var email = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);

        if (context.Request.Method == "POST")
        {
            TotalPostCount++;
            var body = await new StreamReader(context.Request.Body).ReadToEndAsync();
            LastRawBody = body;

            if (path.Contains("/updateTraffic/", StringComparison.OrdinalIgnoreCase))
            {
                CounterWriteRequestCount++;
                // Upstream binds ONLY these two field names. Unknown names are ignored and the counters are
                // overwritten with the bound defaults, which is exactly the silent zero-write hazard.
                var payload = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
                lock (_sync)
                {
                    _clients[email]["up"] = payload.Value<long?>("upload") ?? 0;
                    _clients[email]["down"] = payload.Value<long?>("download") ?? 0;
                }

                await WriteSuccessAsync(context, new JObject());
                return;
            }

            if (path.Contains("/resetTraffic/", StringComparison.OrdinalIgnoreCase))
            {
                ResetRequestCount++;
                lock (_sync)
                {
                    // Upstream guard #1: the reset re-enables, and therefore re-admits, only a client that was
                    // disabled when the reset ran. An already-enabled client produces no enable mutation at all.
                    if (!_clients[email]["enable"]!.Value<bool>())
                    {
                        _clients[email]["enable"] = true;
                        EnableMutationCount++;
                        RuntimeAddUserCount++;
                    }

                    _clients[email]["up"] = 0;
                    _clients[email]["down"] = 0;
                    // And it deletes master-pushed global rows plus per-inbound node rows.
                    _globalTraffic.Remove(email);
                    _nodeTraffic.Remove(email);
                }

                await WriteSuccessAsync(context, new JObject());
                return;
            }

            if (path.Contains("/update/", StringComparison.OrdinalIgnoreCase))
            {
                UpdateRequestCount++;
                var payload = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
                lock (_sync)
                {
                    if (DelayNextUpdate)
                    {
                        DelayNextUpdate = false;
                        _pendingUpdate = (email, payload);
                        context.Response.StatusCode = 504;
                        return;
                    }
                    ApplyClientUpdate(email, payload);
                }

                if (FailUpdateAfterCommit) { context.Response.StatusCode = 503; return; }
                await WriteSuccessAsync(context, new JObject());
                return;
            }

            await WriteSuccessAsync(context, new JObject());
            return;
        }

        if (path.Contains("/traffic/", StringComparison.OrdinalIgnoreCase))
        {
            var traffic = BuildTrafficView(email);
            AfterTrafficRead?.Invoke();
            await WriteSuccessAsync(context, traffic);
            return;
        }

        if (path.Contains("/get/", StringComparison.OrdinalIgnoreCase))
        {
            // An unknown email models the panel's "client not found" envelope: a successful response carrying no object.
            // Returning an empty payload instead of throwing keeps callers honest about a missing client, which is a
            // state the renewal activation step must classify instead of mutating.
            JToken? found;
            lock (_sync)
                found = !HideClientDetail && _clients.TryGetValue(email, out var stored) ? stored.DeepClone() : null;

            await WriteSuccessAsync(context, found);
            return;
        }

        if (path.Contains("/list", StringComparison.OrdinalIgnoreCase))
        {
            JArray list;
            lock (_sync)
                list = new JArray(_clients.Values.Select(item => item.DeepClone()));

            await WriteSuccessAsync(context, list);
            return;
        }

        await WriteSuccessAsync(context, new JObject());
    }

    /// <summary>Builds the traffic view the panel returns, including the master-pushed overlay.</summary>
    /// <param name="email">Client email.</param>
    /// <returns>The traffic object a read returns.</returns>
    private JObject BuildTrafficView(string email)
    {
        lock (_sync)
        {
            var client = _clients[email];
            var up = client["up"]!.Value<long>();
            var down = client["down"]!.Value<long>();

            if (_globalTraffic.TryGetValue(email, out var globals))
            {
                up = Math.Max(up, globals.Max(row => row["up"]!.Value<long>()));
                down = Math.Max(down, globals.Max(row => row["down"]!.Value<long>()));
            }

            return new JObject
            {
                ["email"] = email,
                ["up"] = up,
                ["down"] = down,
                ["total"] = client["totalGB"]!.Value<long>(),
                ["totalGB"] = client["totalGB"]!.Value<long>(),
                ["expiryTime"] = client["expiryTime"]!.Value<long>(),
                ["enable"] = client["enable"]!.Value<bool>()
            };
        }
    }

    /// <summary>Writes a successful panel envelope.</summary>
    /// <param name="context">Request being served.</param>
    /// <param name="obj">Object to place in the envelope's <c>obj</c> property.</param>
    /// <returns>A task that completes when the response has been written.</returns>
    private static async Task WriteSuccessAsync(HttpContext context, JToken? obj)
    {
        context.Response.ContentType = "application/json";
        context.Response.StatusCode = StatusCodes.Status200OK;
        await context.Response.WriteAsync(new JObject { ["success"] = true, ["obj"] = obj }.ToString());
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_app != null)
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
                _app = null;
            }
        }
        finally
        {
            ReleaseInstanceGate();
        }
    }

    private void ReleaseInstanceGate()
    {
        if (!_ownsInstanceGate)
            return;

        _ownsInstanceGate = false;
        InstanceGate.Release();
    }
}
