using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// Selects retry semantics for one XUI v3 HTTP request.
/// </summary>
public enum XuiV3RequestRetryMode
{
    /// <summary>Retry transient failures because the request only reads panel state and has no side effect.</summary>
    ReadOnly,

    /// <summary>Legacy mutation hint. The adapter sends once even for absolute updates.</summary>
    IdempotentMutation,

    /// <summary>Send exactly once because a timeout may hide a committed non-idempotent panel mutation.</summary>
    NoAutomaticRetry
}

/// <summary>
/// Classifies one XUI v3 logical operation so the transport can decide whether an interactive Telegram lane needs a
/// bounded overall wall-clock budget in addition to the provider-oriented per-attempt timeout and retry policy.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ForegroundRead"/> designates user-facing read-only panel operations where the Telegram user is waiting
/// (account lists, account search, account detail reloads, navigation reads, safe renewal target discovery before any
/// mutation). Such requests receive ONE overall wall-clock budget that spans every attempt, every backoff delay, and
/// response reading. When the budget expires no further retry starts and the request fails with a typed
/// <see cref="XuiV3ForegroundReadTimeoutException"/> so the caller can release the Telegram lane with a short retry
/// message.
/// </para>
/// <para>
/// <see cref="BackgroundRead"/> is the default for ordinary read-only calls (expiry/reminder scans, reconciliation,
/// recovery workers, maintenance). Those keep the existing provider-oriented timeout and transient retry budget
/// because a background lane is not waiting interactively.
/// </para>
/// <para>
/// <see cref="IdempotentMutation"/> and <see cref="NoAutomaticRetryMutation"/> document mutation callers. Neither
/// receives this foreground-read budget or makes a non-idempotent mutation retryable. Durable creation may opt into
/// the separate host foreground network lifetime; its POST still has exactly
/// one attempt and any unresolved expiry remains non-replayable.
/// </para>
/// </remarks>
public enum XuiV3RequestExecutionPolicy
{
    /// <summary>
    /// Read-only background/recovery call with the provider-oriented timeout and transient retry policy unchanged.
    /// </summary>
    BackgroundRead,

    /// <summary>
    /// Read-only user-facing call bounded by one overall wall-clock budget across all attempts and backoff.
    /// </summary>
    ForegroundRead,

    /// <summary>
    /// Legacy mutation classification. Like other writes, it has a single attempt.
    /// </summary>
    IdempotentMutation,

    /// <summary>
    /// Mutating call sent exactly once because a timeout may hide a committed non-idempotent panel mutation.
    /// </summary>
    NoAutomaticRetryMutation
}

/// <summary>
/// Raised when a <see cref="XuiV3RequestExecutionPolicy.ForegroundRead"/> XUI v3 logical request exhausts its overall
/// wall-clock budget before a successful response. The Telegram lane is released when this escapes to the handler.
/// </summary>
/// <remarks>
/// This type extends <see cref="TimeoutException"/> so generic Telegram handlers classify it as an external timeout
/// and show a user-safe retry message. It deliberately carries no panel URL, token, endpoint, response body, or stack
/// details, so rendering this exception to Telegram can never leak provider secrets.
/// </remarks>
public sealed class XuiV3ForegroundReadTimeoutException : TimeoutException
{
    /// <summary>
    /// Creates the typed foreground timeout with the overall budget that expired.
    /// </summary>
    /// <param name="budget">
    /// The overall wall-clock budget in effect for the read. Exposed only as a duration, never as a panel secret.
    /// </param>
    public XuiV3ForegroundReadTimeoutException(TimeSpan budget)
        : base($"XUI v3 foreground read exceeded its overall {budget.TotalSeconds:0} second budget.")
    {
        Budget = budget;
    }

    /// <summary>Gets the overall wall-clock budget that expired for this foreground read.</summary>
    public TimeSpan Budget { get; }
}

/// <summary>Private panel response with explicit acknowledgement independent of HTTP status.</summary>
/// <typeparam name="T">Endpoint-specific object type, potentially containing credentials.</typeparam>
public class XuiV3ApiResponse<T>
{
    /// <summary>Whether the panel explicitly acknowledged the operation.</summary>
    [JsonProperty("success")]
    public bool Success { get; set; }

    /// <summary>Fixed diagnostic category after adapter decoding. Raw provider text stays inside the adapter.</summary>
    [JsonProperty("msg")]
    public string? Msg { get; set; }

    /// <summary>Local duplicate hint for creation read-back. Provider JSON cannot set this flag directly.</summary>
    [JsonIgnore]
    public bool PossibleDuplicate { get; internal set; }

    /// <summary>Optional payload. Callers must verify success, presence and identity before use.</summary>
    [JsonProperty("obj")]
    public T? Obj { get; set; }
}

/// <summary>Reports a panel HTTP or protocol failure without retaining identifiers, payloads or nested errors.</summary>
/// <remarks>Failure alone cannot prove rejection. Check existing durable evidence before resolving a mutation.</remarks>
public sealed class XuiV3ApiException : Exception
{
    /// <summary>Numeric HTTP failure status, or zero when a successful response was undecodable.</summary>
    public int StatusCode { get; }

    /// <summary>Whether a creation conflict warrants a read by reserved identity. This is never proof of application.</summary>
    public bool PossibleDuplicate { get; }

    /// <summary>Converts a failed exchange to fixed, safe diagnostic fields.</summary>
    /// <param name="statusCode">HTTP error status or zero for an invalid acknowledgement.</param>
    /// <param name="possibleDuplicate">Whether the discarded error body matched a legacy duplicate marker.</param>
    /// <remarks>The transport discards provider content before the exception can reach any logger.</remarks>
    internal XuiV3ApiException(int statusCode, bool possibleDuplicate = false)
        : base(statusCode == 0 ? "Invalid XUI v3 response." : $"XUI v3 request failed with HTTP status {statusCode}.")
    {
        StatusCode = statusCode;
        PossibleDuplicate = statusCode == 409 || possibleDuplicate;
    }
}

/// <summary>Private create body for a single panel client and its inbound memberships.</summary>
public class XuiV3ClientCreateRequest
{
    /// <summary>Protocol credentials and quota selected by the authorized caller.</summary>
    [JsonProperty("client")]
    public XuiV3ClientPayload? Client { get; set; }

    /// <summary>Panel-local inbound IDs to attach on creation.</summary>
    [JsonProperty("inboundIds")]
    public List<int> InboundIds { get; set; } = new List<int>();
}

/// <summary>Private client fields shared by the read model and outgoing XUI requests.</summary>
public class XuiV3ClientPayload
{
    /// <summary>Panel account key, distinct from a Telegram user ID.</summary>
    [JsonProperty("email")]
    public string? Email { get; set; }

    /// <summary>
    /// Protocol UUID read from the global clients API's <c>uuid</c> response property.
    /// </summary>
    /// <remarks>
    /// This is an internal canonical property. Before an update request is sent,
    /// <see cref="Adminbot.Infrastructure.Xui.XuiWire.PrepareClientUpdatePayload"/> maps it to the 3x-ui wire-client property <c>id</c>; it must not be
    /// serialized directly as <c>uuid</c> in an update body.
    /// </remarks>
    [JsonProperty("uuid")]
    public string? Uuid { get; set; }

    /// <summary>Optional protocol password. Never log or display outside authorized delivery.</summary>
    [JsonProperty("password")]
    public string? Password { get; set; }

    /// <summary>Quota in bytes despite the historical JSON name. Zero denotes unlimited traffic.</summary>
    [JsonProperty("totalGB")]
    public long TotalGB { get; set; }

    /// <summary>Panel expiry in Unix milliseconds, zero for no expiry or a negative relative duration.</summary>
    [JsonProperty("expiryTime")]
    public long ExpiryTime { get; set; }

    /// <summary>Telegram user ID recorded by the panel. Alone it cannot authorize account management.</summary>
    [JsonProperty("tgId")]
    public long TgId { get; set; }

    /// <summary>Panel IP limit, with zero disabling this limit.</summary>
    [JsonProperty("limitIp")]
    public int LimitIp { get; set; }

    /// <summary>Whether the client is enabled in the panel configuration.</summary>
    [JsonProperty("enable")]
    public bool Enable { get; set; } = true;

    /// <summary>Private subscription identifier used for authorized link retrieval.</summary>
    [JsonProperty("subId")]
    public string? SubId { get; set; }

    /// <summary>Optional protocol flow name.</summary>
    [JsonProperty("flow")]
    public string? Flow { get; set; }

    /// <summary>Private panel metadata that may contain account ownership details.</summary>
    [JsonProperty("comment")]
    public string? Comment { get; set; }

    /// <summary>Optional panel client group name.</summary>
    [JsonProperty("group")]
    public string? Group { get; set; }

    /// <summary>Opaque reverse connection configuration preserved on updates.</summary>
    [JsonProperty("reverse")]
    public JToken? Reverse { get; set; }

    /// <summary>Unknown panel fields retained across reads and detached update conversion.</summary>
    [JsonExtensionData]
    public IDictionary<string, JToken>? Extra { get; set; }
}

/// <summary>Client detail as returned by the panel after optional wrapper normalization.</summary>
public class XuiV3Client : XuiV3ClientPayload
{
    /// <summary>Panel database row ID, distinct from the protocol UUID.</summary>
    [JsonProperty("id")]
    public int Id { get; set; }

    /// <summary>Inbound IDs reported by this panel for the client.</summary>
    [JsonProperty("inboundIds")]
    public List<int> InboundIds { get; set; } = new List<int>();

    /// <summary>Optional usage snapshot, absent on some panel versions.</summary>
    [JsonProperty("traffic")]
    public XuiV3ClientTraffic? Traffic { get; set; }
}

/// <summary>Usage and expiry reported by the panel for one client.</summary>
public class XuiV3ClientTraffic
{
    /// <summary>Panel account key for this traffic snapshot.</summary>
    [JsonProperty("email")]
    public string? Email { get; set; }

    /// <summary>Uploaded bytes reported by the panel.</summary>
    [JsonProperty("up")]
    public long Up { get; set; }

    /// <summary>Downloaded bytes reported by the panel.</summary>
    [JsonProperty("down")]
    public long Down { get; set; }

    /// <summary>Traffic quota in bytes under the traffic endpoint field name.</summary>
    [JsonProperty("total")]
    public long Total { get; set; }

    /// <summary>Alternate quota field in bytes on compatible panels.</summary>
    [JsonProperty("totalGB")]
    public long TotalGB { get; set; }

    /// <summary>Panel expiry value in milliseconds using the client expiry convention.</summary>
    [JsonProperty("expiryTime")]
    public long ExpiryTime { get; set; }

    /// <summary>Whether the traffic record is enabled.</summary>
    [JsonProperty("enable")]
    public bool Enable { get; set; }
}

/// <summary>
/// Exact JSON body accepted by <c>POST /panel/api/clients/updateTraffic/{email}</c>.
/// </summary>
/// <remarks>
/// Proved against upstream 3x-ui v3.7.0/v3.4.2 <c>ClientController.updateTrafficByEmail</c>, which binds struct
/// fields tagged <c>json:"upload"</c> and <c>json:"download"</c>. Every property carries an explicit
/// <see cref="JsonPropertyAttribute" /> so a future C# rename cannot silently change the wire contract: the panel ignores
/// unknown fields and would answer HTTP 200 while storing zero, which is data loss rather than an error.
///
/// Both values are absolute counters, not deltas, and this endpoint changes nothing except the single shared
/// <c>client_traffics</c> row selected by email.
/// </remarks>
public sealed class XuiV3TrafficUpdateRequest
{
    /// <summary>Absolute uploaded byte counter to store in <c>client_traffics.up</c>.</summary>
    [JsonProperty("upload")]
    public long Upload { get; set; }

    /// <summary>Absolute downloaded byte counter to store in <c>client_traffics.down</c>.</summary>
    [JsonProperty("download")]
    public long Download { get; set; }
}
