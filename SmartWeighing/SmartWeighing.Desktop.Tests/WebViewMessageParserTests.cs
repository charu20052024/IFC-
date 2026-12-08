using System.Text.Json;

namespace SmartWeighing.Desktop.Tests;

public sealed class WebViewMessageParserTests
{
    private static void AssertTrue(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Assertion failed: {message}");
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Assertion failed ({message}): expected '{expected}', got '{actual}'");
    }

    public void TryParse_AcceptsStringifiedJsonFromWebviewTs()
    {
        var inner = JsonSerializer.Serialize(new
        {
            type = "purchase.saveDraft",
            payload = new
            {
                requestId = "req-str-1",
                draft = new
                {
                    supplierId = "sup-1",
                    taxMode = "exclusive",
                },
            },
        });
        var webMessageAsJson = JsonSerializer.Serialize(inner);

        var ok = WebViewMessageParser.TryParse(
            webMessageAsJson,
            out var message,
            out var requestId,
            out var error);

        AssertTrue(ok, $"Expected parse to succeed, got error: {error}");
        AssertTrue(message is not null, "Parsed message is non-null");
        AssertEqual("purchase.saveDraft", message!.Type, "Message type");
        AssertEqual("req-str-1", requestId, "Extracted requestId");
        AssertEqual(JsonValueKind.Object, message.Payload.ValueKind, "Payload object");
        AssertEqual("sup-1", message.Payload.GetProperty("draft").GetProperty("supplierId").GetString(), "Nested draft supplierId");
    }

    public void TryParse_AcceptsObjectFormAndCaseInsensitiveKeys()
    {
        const string lowerObject = """{"type":"purchase.list","payload":{"requestId":"req-obj-1","filter":{"status":"all"}}}""";
        var okLower = WebViewMessageParser.TryParse(lowerObject, out var msgLower, out var ridLower, out var errLower);

        AssertTrue(okLower, $"Lowercase object parse failed: {errLower}");
        AssertEqual("purchase.list", msgLower!.Type, "Lowercase type");
        AssertEqual("req-obj-1", ridLower, "Lowercase requestId");
        AssertEqual("all", msgLower.Payload.GetProperty("filter").GetProperty("status").GetString(), "Nested filter status");

        const string pascalObject = """{"Type":"supplier.list","Payload":{"RequestId":"req-obj-2"}}""";
        var okPascal = WebViewMessageParser.TryParse(pascalObject, out var msgPascal, out var ridPascal, out var errPascal);

        AssertTrue(okPascal, $"PascalCase object parse failed: {errPascal}");
        AssertEqual("supplier.list", msgPascal!.Type, "PascalCase type");
        AssertEqual("req-obj-2", ridPascal, "PascalCase requestId");

        const string noPayload = """{"type":"product.list"}""";
        var okNoPayload = WebViewMessageParser.TryParse(noPayload, out var msgNoPayload, out _, out var errNoPayload);
        AssertTrue(okNoPayload, $"Missing payload failed: {errNoPayload}");
        AssertEqual(JsonValueKind.Object, msgNoPayload!.Payload.ValueKind, "Default empty payload object");
    }

    public void TryParse_RejectsMissingOrInvalidType_WhilePreservingRequestId()
    {
        var missingType = JsonSerializer.Serialize("""{"payload":{"requestId":"req-missing-type"}}""");
        var okMissing = WebViewMessageParser.TryParse(missingType, out var m1, out var r1, out var e1);
        AssertTrue(!okMissing && m1 is null, "Missing type rejected");
        AssertEqual("req-missing-type", r1, "RequestId preserved on missing type");
        AssertTrue(!string.IsNullOrWhiteSpace(e1), "Error populated on missing type");

        const string blankType = """{"type":"   ","payload":{"requestId":"req-blank-type"}}""";
        var okBlank = WebViewMessageParser.TryParse(blankType, out var m2, out var r2, out var e2);
        AssertTrue(!okBlank && m2 is null, "Blank type rejected");
        AssertEqual("req-blank-type", r2, "RequestId preserved on blank type");
        AssertTrue(!string.IsNullOrWhiteSpace(e2), "Error populated on blank type");

        const string numericType = """{"type":123,"payload":{"requestId":"req-num-type"}}""";
        var okNum = WebViewMessageParser.TryParse(numericType, out var m3, out var r3, out var e3);
        AssertTrue(!okNum && m3 is null, "Non-string type rejected");
        AssertEqual("req-num-type", r3, "RequestId preserved on non-string type");
        AssertTrue(!string.IsNullOrWhiteSpace(e3), "Error populated on non-string type");
    }

    public void TryParse_RejectsMalformedAndNonObjectMessages()
    {
        var okBadJson = WebViewMessageParser.TryParse("{not json", out var m1, out var r1, out var e1);
        AssertTrue(!okBadJson && m1 is null && r1 is null, "Malformed JSON rejected");
        AssertTrue(!string.IsNullOrWhiteSpace(e1), "Error populated for malformed JSON");

        var okArray = WebViewMessageParser.TryParse("[1, 2, 3]", out var m2, out _, out var e2);
        AssertTrue(!okArray && m2 is null, "Array root rejected");
        AssertTrue(!string.IsNullOrWhiteSpace(e2), "Error populated for non-object JSON");

        var okEmptyString = WebViewMessageParser.TryParse("\"\"", out var m3, out _, out var e3);
        AssertTrue(!okEmptyString && m3 is null, "Empty stringified message rejected");
        AssertTrue(!string.IsNullOrWhiteSpace(e3), "Error populated for empty string");
    }
}
