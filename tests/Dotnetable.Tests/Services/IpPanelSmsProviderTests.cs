using System.Net;
using System.Text.Json;
using Dotnetable.Application.DTOs;
using Dotnetable.Infrastructure.Sms;
using FluentAssertions;
using Xunit;

namespace Dotnetable.Tests.Services;

public class IpPanelSmsProviderTests
{
    [Fact]
    public async Task PlainSend_UsesEdgeWebservice_AndIranDefaultWhenCountryCodeIsEmpty()
    {
        var capture = new CaptureHandler("""{"data":{"message_outbox_ids":[42]},"meta":{"status":true}}""");
        var provider = new IpPanelSmsProvider(new SingleClientFactory(capture));

        var result = await provider.SendAsync(Context(), "", "09121234567", "سلام", CancellationToken.None);

        result.Success.Should().BeTrue();
        result.MessageId.Should().Be("42");
        capture.Url.Should().Be("https://edge.ippanel.com/v1/api/send");
        capture.Authorization.Should().Be("token-from-panel");
        using var json = JsonDocument.Parse(capture.Body);
        json.RootElement.GetProperty("sending_type").GetString().Should().Be("webservice");
        json.RootElement.GetProperty("from_number").GetString().Should().Be("+983000505");
        json.RootElement.GetProperty("message").GetString().Should().Be("سلام");
        json.RootElement.GetProperty("params").GetProperty("recipients")[0].GetString().Should().Be("+989121234567");
    }

    [Theory]
    [InlineData("98", "09121234567", "+989121234567")]
    [InlineData("", "+447911123456", "+447911123456")]
    [InlineData("", "00989121234567", "+989121234567")]
    public async Task PlainSend_FormatsRecipient(string countryCode, string phone, string expected)
    {
        var capture = new CaptureHandler("""{"meta":{"status":true}}""");
        var provider = new IpPanelSmsProvider(new SingleClientFactory(capture));

        var result = await provider.SendAsync(Context(), countryCode, phone, "hi", CancellationToken.None);

        result.Success.Should().BeTrue();
        using var json = JsonDocument.Parse(capture.Body);
        json.RootElement.GetProperty("params").GetProperty("recipients")[0].GetString().Should().Be(expected);
    }

    [Fact]
    public async Task PlainSend_ReportsGatewayRejection()
    {
        var capture = new CaptureHandler(
            """{"meta":{"status":false,"message":"شماره فرستنده نامعتبر است"}}""",
            HttpStatusCode.UnprocessableEntity);
        var provider = new IpPanelSmsProvider(new SingleClientFactory(capture));

        var result = await provider.SendAsync(Context(), "", "09121234567", "hi", CancellationToken.None);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("شماره فرستنده نامعتبر است");
    }

    private static SmsSettingContext Context() => new()
    {
        Provider = "IpPanel",
        SenderNumber = "+983000505",
        SettingsJson = """{"ApiKey":" token-from-panel "}""",
    };

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class CaptureHandler(string responseBody, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? Url { get; private set; }
        public string? Authorization { get; private set; }
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Url = request.RequestUri?.ToString();
            Authorization = request.Headers.TryGetValues("Authorization", out var values) ? values.Single() : null;
            Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(responseBody) };
        }
    }
}
