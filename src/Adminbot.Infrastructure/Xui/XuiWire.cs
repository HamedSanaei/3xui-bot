using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Adminbot.Infrastructure.Xui;

/// <summary>Maps private XUI JSON to detached wire models and builds outgoing request bodies.</summary>
/// <remarks>No authorization, storage, network calls or logging. The host verifies identity before use.</remarks>
public static class XuiWire
{
    /// <summary>Keep absent optional fields out of both create and update requests.</summary>
    private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
    {
        NullValueHandling = NullValueHandling.Ignore
    };

    /// <summary>Parses a standard acknowledgement without interpreting a missing flag as rejection.</summary>
    /// <typeparam name="T">Endpoint-specific private response object.</typeparam>
    /// <param name="raw">Required HTTP success body, never suitable for logging.</param>
    /// <returns>Non-null envelope. Inspect success and validate any required payload separately.</returns>
    /// <remarks>Parsing runs outside the retry loop. Invalid acknowledgements leave writes unresolved.</remarks>
    /// <exception cref="XuiV3ApiException">The response is incomplete, ambiguous or incompatible.</exception>
    /// <example><code>var result = XuiWire.ParseEnvelope&lt;JToken&gt;(raw);</code></example>
    public static XuiV3ApiResponse<T> ParseEnvelope<T>(string raw) =>
        Decode(raw, Envelope<T>);

    /// <summary>Accepts both direct arrays and standard envelopes from links and subLinks.</summary>
    /// <param name="raw">Required private JSON containing owner-only configurations.</param>
    /// <returns>Ordered, possibly empty link list or a failed panel envelope. Never log the links.</returns>
    /// <remarks>Preserves casing and duplicates for the existing delivery policy.</remarks>
    /// <exception cref="InvalidDataException">Malformed JSON or unsupported link format.</exception>
    /// <example><code>var links = XuiWire.ParseLinks(raw);</code></example>
    public static XuiV3ApiResponse<List<string>> ParseLinks(string raw)
    {
        try
        {
            return Decode(raw, token => token is JArray list
                ? new XuiV3ApiResponse<List<string>> { Success = true, Obj = list.ToObject<List<string>>() }
                : Envelope<List<string>>(token));
        }
        catch (XuiV3ApiException)
        {
            throw new InvalidDataException("Invalid XUI v3 link response.");
        }
    }

    /// <summary>Decodes a private subscription without retaining JSON errors containing configuration data.</summary>
    /// <param name="raw">Required subscription body from the configured server.</param>
    /// <returns>Parsed token for authorized delivery only.</returns>
    /// <remarks>Never retries a failed conversion or records its input.</remarks>
    /// <exception cref="XuiV3ApiException">Invalid subscription JSON.</exception>
    /// <example><code>var token = XuiWire.ParseSubscription(raw);</code></example>
    public static JToken ParseSubscription(string raw) => Decode(raw, token => token);

    /// <summary>Verifies the acknowledgement before Json.NET can coerce it or overwrite a duplicate.</summary>
    /// <typeparam name="T">Private payload type requested by the endpoint.</typeparam>
    /// <param name="token">Required parsed panel response.</param>
    /// <returns>Non-null acknowledgement with optional endpoint payload.</returns>
    /// <remarks>Use inside Decode so conversion failures stay private.</remarks>
    /// <exception cref="JsonException">Invalid or missing acknowledgement.</exception>
    /// <example><code>var result = Decode(raw, Envelope&lt;JToken&gt;);</code></example>
    private static XuiV3ApiResponse<T> Envelope<T>(JToken token)
    {
        if (token is not JObject obj ||
            obj.GetValue("success", StringComparison.OrdinalIgnoreCase)?.Type != JTokenType.Boolean ||
            obj.Properties().Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != obj.Count)
            throw new JsonException();
        var result = obj.ToObject<XuiV3ApiResponse<T>>() ?? throw new JsonException();
        // Existing callers log or display Msg. Preserve only the evidence needed by their exact checks.
        result.PossibleDuplicate = CouldIndicateExistingClient(result.Msg);
        result.Msg = ClassifyMessage(result.Msg);
        return result;
    }

    /// <summary>Reduces untrusted provider text to the fixed categories used by creation and recovery.</summary>
    /// <param name="message">Optional private panel response. May contain credentials or account identifiers.</param>
    /// <returns>A fixed classification or null for unknown or empty input. Arbitrary provider text never escapes.</returns>
    /// <remarks>Only the exact historical absence marker is authoritative for the operator's detail probe.
    /// Validation suffixes retain their original ordinal matching. A duplicate hint only permits a read.</remarks>
    /// <example><code>var category = ClassifyMessage(response.Msg);</code></example>
    private static string? ClassifyMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return null;
        var value = message.Trim();
        if (value == "Obtain (record not found)") return "Obtain (record not found)";
        if (CreationRejection(value) is { } rejection) return rejection;
        if (value.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("gateway", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("temporar", StringComparison.OrdinalIgnoreCase) ||
            Enumerable.Range(520, 8).Any(status => value.Contains($"status {status}", StringComparison.OrdinalIgnoreCase)))
            return "temporary failure";
        return null;
    }

    /// <summary>Recognizes the three panel validations that precede client creation.</summary>
    /// <param name="message">Optional private provider text or previously classified message.</param>
    /// <returns>The matching fixed validation, or null when rejection has not been established.</returns>
    /// <remarks>Use only on a negative acknowledgement. Timeouts, conflicts and missing fields never prove rejection.</remarks>
    /// <example><code>var reason = XuiWire.CreationRejection(response.Msg);</code></example>
    public static string? CreationRejection(string? message)
    {
        var value = message?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        foreach (var validation in new[] { "empty payload", "client email is required", "at least one inbound is required" })
            if (value == validation || value.EndsWith(": " + validation, StringComparison.Ordinal))
                return validation;
        return null;
    }

    /// <summary>Contains provider-specific parsing failures at the adapter boundary.</summary>
    /// <typeparam name="T">Detached conversion result.</typeparam>
    /// <param name="raw">Required untrusted JSON, potentially containing secrets.</param>
    /// <param name="convert">Local projection that must not perform I/O.</param>
    /// <returns>The converted private response on success.</returns>
    /// <remarks>Discards exception chains because even property paths can contain credentials.</remarks>
    /// <exception cref="XuiV3ApiException">Malformed, duplicate or unconvertible JSON.</exception>
    /// <example><code>Decode(raw, Envelope&lt;JToken&gt;);</code></example>
    private static T Decode<T>(string raw, Func<JToken, T> convert)
    {
        try
        {
            return convert(JToken.Parse(raw, new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
            }));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException
            or InvalidCastException or FormatException or OverflowException)
        {
            throw new XuiV3ApiException(0);
        }
    }

    /// <summary>
    /// Checks whether a panel message appears to describe an already existing client/email.
    /// </summary>
    /// <param name="message">Response message or body returned by 3x-ui.</param>
    /// <returns><c>true</c> when the message contains common duplicate-client wording; otherwise <c>false</c>.</returns>
    /// <remarks>Only a reason to probe by reserved identity. Never replay a create based on this hint.</remarks>
    /// <example><code>if (XuiWire.CouldIndicateExistingClient(response.Msg)) await ReadBackAsync();</code></example>
    internal static bool CouldIndicateExistingClient(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        return message.Contains("already", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("exist", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("重复", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("تکراری", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Normalizes direct and nested 3x-ui client-detail envelopes into one detached client snapshot.
    /// </summary>
    /// <param name="response">
    /// Authenticated response returned by <c>GET /panel/api/clients/get/{email}</c>. Its object may be either the
    /// client itself or a wrapper containing <c>client</c> plus top-level <c>inboundIds</c>. The response can contain
    /// UUID, SubId, comment, and other private account data and must never be logged or exposed directly.
    /// </param>
    /// <returns>
    /// A new response envelope whose object is the normalized client. An unsuccessful panel envelope stays
    /// unsuccessful. A successful but malformed payload becomes an unsuccessful, identifier-free result with no
    /// client so callers fail closed instead of comparing an empty object with an authorized list row.
    /// </returns>
    /// <remarks>
    /// Current 3x-ui releases return <c>obj.client</c> and keep inbound membership in <c>obj.inboundIds</c>, while
    /// older compatible deployments may return the client directly in <c>obj</c>. This pure conversion never
    /// invents missing IDs or credentials. Downstream identity checks remain authoritative.
    /// </remarks>
    /// <example>
    /// <code>
    /// var normalized = NormalizeClientDetailResponse(rawResponse);
    /// if (normalized.Success)
    ///     use(normalized.Obj);
    /// </code>
    /// </example>
    public static XuiV3ApiResponse<XuiV3Client> NormalizeClientDetailResponse(
        XuiV3ApiResponse<JToken>? response)
    {
        if (response?.Success != true)
        {
            return new XuiV3ApiResponse<XuiV3Client>
            {
                Success = false,
                Msg = response?.Msg
            };
        }

        var payload = response.Obj;
        XuiV3Client? client = null;
        try
        {
            if (payload is JObject wrapper && wrapper.TryGetValue("client", StringComparison.OrdinalIgnoreCase, out var nested))
            {
                // A broken wrapper cannot fall back to an unrelated outer email.
                if (nested is not JObject nestedClient)
                    throw new JsonException();
                client = nestedClient.ToObject<XuiV3Client>();
                if (client != null && wrapper.GetValue("inboundIds", StringComparison.OrdinalIgnoreCase)
                    is { Type: not JTokenType.Null } membership)
                {
                    if (membership is not JArray inboundIds) throw new JsonException();
                    client.InboundIds = inboundIds
                        .Values<int>()
                        .Where(id => id > 0)
                        .Distinct()
                        .ToList();
                }

                if (client != null &&
                    client.Traffic == null &&
                    wrapper.GetValue("traffic", StringComparison.OrdinalIgnoreCase) is JObject traffic)
                {
                    client.Traffic = traffic.ToObject<XuiV3ClientTraffic>();
                }
            }
            else if (payload != null && payload.Type is not JTokenType.Null and not JTokenType.Undefined)
            {
                client = payload.ToObject<XuiV3Client>();
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or InvalidCastException or FormatException or OverflowException)
        {
            // Parsing failures are intentionally collapsed into the identifier-free malformed result below. Raw panel
            // payloads and embedded client credentials must never appear in operational or Telegram logs.
            client = null;
        }

        if (client == null || string.IsNullOrWhiteSpace(client.Email))
        {
            return new XuiV3ApiResponse<XuiV3Client>
            {
                Success = false,
                Msg = "Client detail response did not contain a client identity."
            };
        }

        return new XuiV3ApiResponse<XuiV3Client>
        {
            Success = true,
            Msg = response.Msg,
            Obj = client
        };
    }

    /// <summary>
    /// Creates an isolated v3 update payload using the request contract expected by 3x-ui 3.4.x and normalizes a
    /// legacy <c>allowedIPs</c> extension value into the required JSON string-array shape.
    /// </summary>
    /// <param name="client">
    /// The source client payload built from an XUI panel response. It may contain arbitrary panel extension data;
    /// a null value is allowed only to preserve the prior API behavior of sending a null request body.
    /// </param>
    /// <returns>
    /// A detached JSON object suitable for the update endpoint, or null when <paramref name="client"/> is null.
    /// The UUID is emitted as <c>id</c>, while response-only aliases such as <c>uuid</c> are omitted. The source payload
    /// and its extension-data dictionary remain unchanged.
    /// </returns>
    /// <remarks>
    /// The global clients read API returns a database record whose protocol UUID is named <c>uuid</c>, but the update
    /// controller binds the request to 3x-ui's wire client model where that same protocol UUID is named <c>id</c>.
    /// Sending <c>uuid</c> therefore causes 3x-ui 3.4.x to preserve the old credential. This boundary deliberately
    /// separates those two contracts. The copy also retains password, auth/security extension fields, Telegram id,
    /// subId, flow, group, reverse, and access-control data so updates do not erase unrelated account settings.
    /// </remarks>
    /// <example>
    /// <code>
    /// var requestBody = PrepareClientUpdatePayload(client);
    /// // requestBody["id"] contains the protocol UUID; requestBody has no "uuid" property.
    /// </code>
    /// </example>
    public static JObject? PrepareClientUpdatePayload(XuiV3ClientPayload? client)
    {
        if (client == null)
            return null;

        var extra = client.Extra == null
            ? null
            : client.Extra.ToDictionary(
                pair => pair.Key,
                pair => pair.Value?.DeepClone() ?? JValue.CreateNull(),
                StringComparer.Ordinal);

        NormalizeAllowedIpsExtension(extra);

        // `id` is the protocol UUID in model.Client request bodies. It is not the numeric ClientRecord id returned
        // by GET /clients/get and /clients/list. Remove stale response aliases before adding the credential value.
        RemoveExtensionKey(extra, "id");
        RemoveExtensionKey(extra, "uuid");

        var detached = new XuiV3ClientPayload
        {
            Email = client.Email,
            Password = client.Password,
            TotalGB = client.TotalGB,
            ExpiryTime = client.ExpiryTime,
            TgId = client.TgId,
            LimitIp = client.LimitIp,
            Enable = client.Enable,
            SubId = client.SubId,
            Flow = client.Flow,
            Comment = client.Comment,
            Group = client.Group,
            Reverse = client.Reverse?.DeepClone(),
            Extra = extra
        };

        var requestBody = JObject.FromObject(detached, JsonSerializer.Create(JsonSettings));
        requestBody.Remove("uuid");
        if (!string.IsNullOrWhiteSpace(client.Uuid))
            requestBody["id"] = client.Uuid.Trim();
        return requestBody;
    }

    /// <summary>
    /// Removes every extension-data entry whose name matches a typed or transport-only JSON property.
    /// </summary>
    /// <param name="extra">
    /// Detached extension data copied from a panel response. Null is allowed and results in no operation.
    /// </param>
    /// <param name="key">
    /// Case-insensitive JSON property name to remove. The value must be a known typed or response-only field and must
    /// never be derived from untrusted user text.
    /// </param>
    /// <remarks>
    /// Json.NET extension data can otherwise emit duplicate identity properties. For client updates this is especially
    /// dangerous because response <c>id</c> is numeric while request <c>id</c> is the protocol UUID.
    /// </remarks>
    private static void RemoveExtensionKey(IDictionary<string, JToken>? extra, string key)
    {
        if (extra == null || string.IsNullOrWhiteSpace(key))
            return;

        foreach (var matchingKey in extra.Keys
                     .Where(candidate => string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase))
                     .ToList())
        {
            extra.Remove(matchingKey);
        }
    }

    /// <summary>
    /// Normalizes the optional XUI <c>allowedIPs</c> extension in a detached payload dictionary.
    /// </summary>
    /// <param name="extra">
    /// Detached extension data copied from an XUI client payload. The dictionary may be null or may contain arbitrary
    /// keys returned by different 3x-ui versions. This method only changes keys whose name equals
    /// <c>allowedIPs</c> without regard to casing.
    /// </param>
    /// <remarks>
    /// Current 3x-ui parses <c>allowedIPs</c> as <c>[]string</c>. A previous panel may return a comma-separated string
    /// or a JSON-array string, so this method removes every casing variant and writes one canonical JSON array. Keeping
    /// the conversion at the outgoing API boundary avoids changing the historical panel object held by renewal logic.
    /// </remarks>
    private static void NormalizeAllowedIpsExtension(IDictionary<string, JToken>? extra)
    {
        if (extra == null)
            return;

        var matchingKeys = extra.Keys
            .Where(key => string.Equals(key, "allowedIPs", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matchingKeys.Count == 0)
            return;

        var source = matchingKeys
            .Select(key => extra[key])
            .FirstOrDefault(token => token != null && token.Type != JTokenType.Null);

        foreach (var key in matchingKeys)
            extra.Remove(key);

        // 3x-ui 3.4.x unmarshals this field into Go []string, so a legacy raw string must never be forwarded.
        extra["allowedIPs"] = new JArray(ReadAllowedIpValues(source));
    }

    /// <summary>
    /// Extracts individual IP or CIDR entries from an XUI extension token without validating the network syntax.
    /// </summary>
    /// <param name="source">
    /// The raw <c>allowedIPs</c> token returned by a panel. It may be a JSON array, a JSON-array string, a
    /// comma/newline/semicolon-separated string, or null when the legacy field was empty.
    /// </param>
    /// <returns>
    /// Distinct non-empty textual entries in their original order. The collection can be empty, which serializes as
    /// an empty JSON array and means the panel receives no explicit IP restrictions from this field.
    /// </returns>
    /// <remarks>
    /// This helper deliberately preserves values rather than attempting to decide whether they are valid IPv4, IPv6,
    /// or CIDR expressions. The panel remains the authority for semantic validation; the bot only fixes the JSON type
    /// mismatch that otherwise rejects renewals before panel validation can run.
    /// </remarks>
    private static IReadOnlyList<string> ReadAllowedIpValues(JToken? source)
    {
        if (source == null || source.Type == JTokenType.Null)
            return Array.Empty<string>();

        IEnumerable<string> values;
        if (source is JArray array)
        {
            values = array
                .Where(item => item != null && item.Type != JTokenType.Null)
                .Select(item => item.ToString().Trim());
        }
        else
        {
            var raw = source.ToString().Trim();
            if (raw.StartsWith("[", StringComparison.Ordinal))
            {
                try
                {
                    var parsed = JArray.Parse(raw);
                    values = parsed
                        .Where(item => item != null && item.Type != JTokenType.Null)
                        .Select(item => item.ToString().Trim());
                }
                catch (JsonReaderException)
                {
                    values = SplitAllowedIpValues(raw);
                }
            }
            else
            {
                values = SplitAllowedIpValues(raw);
            }
        }

        return values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Splits a legacy textual allowed-IP value into its individual entries.
    /// </summary>
    /// <param name="raw">
    /// The raw string returned by an older panel response. It may contain comma, semicolon, carriage-return, or
    /// newline separators and may be empty.
    /// </param>
    /// <returns>
    /// Candidate IP or CIDR entries with surrounding whitespace removed. The result can be empty.
    /// </returns>
    /// <remarks>
    /// This method is used only after a JSON-array parse was not applicable. It keeps the normalizer compatible with
    /// legacy panel values such as <c>1.2.3.4, 5.6.7.8</c> without changing their contents.
    /// </remarks>
    private static IEnumerable<string> SplitAllowedIpValues(string raw)
        => (raw ?? string.Empty).Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim());

    /// <summary>
    /// Creates fresh HTTP content for a request attempt from a JSON body or prebuilt content.
    /// </summary>
    /// <param name="body">
    /// Request body object. JSON objects are serialized into a new <see cref="StringContent"/> for every attempt.
    /// Prebuilt <see cref="HttpContent"/> values should only be used by non-retried legacy callers.
    /// </param>
    /// <returns>A disposable HTTP content object, or <c>null</c> for body-less requests.</returns>
    /// <remarks>Each JSON attempt owns its content. A supplied HTTP body permits a single attempt only.</remarks>
    /// <example><code>using var content = XuiWire.BuildContent(payload);</code></example>
    public static HttpContent? BuildContent(object? body) => body switch
    {
        null => null,
        HttpContent content => content,
        _ => new StringContent(JsonConvert.SerializeObject(body, JsonSettings), Encoding.UTF8, "application/json")
    };
}
