
using DigitalHeroes.UrlAudit.Api.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Resend;

namespace DigitalHeroes.UrlAudit.Tests;

public class ResendEmailServiceTests
{
    [Fact]
    public async Task SendPasswordResetEmailAsync_EncodesResetLinkInHtml()
    {
        // Arrange
        var resendMock = new Mock<IResend>();
        EmailMessage? capturedMessage = null;

        resendMock
            .Setup(x => x.EmailSendAsync(
                It.IsAny<EmailMessage>(),
                It.IsAny<CancellationToken>()))
            .Callback<EmailMessage, CancellationToken>(
                (message, _) => capturedMessage = message)
            .ReturnsAsync(
                 new ResendResponse<Guid>(
                 Guid.NewGuid(),
                 null!));

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Resend:FromEmail"] = "test@example.com"
            })
            .Build();

        var logger = Mock.Of<ILogger<ResendEmailService>>();

        var service = new ResendEmailService(
            resendMock.Object,
            configuration,
            logger);

        const string maliciousLink =
            "https://example.com/reset?token=abc\" onmouseover=\"alert(1)";

        // Act
        await service.SendPasswordResetEmailAsync(
            "user@example.com",
            maliciousLink);

        // Assert
        Assert.NotNull(capturedMessage);
        Assert.Contains("&quot;", capturedMessage.HtmlBody);
        Assert.DoesNotContain(
            "href=\"https://example.com/reset?token=abc\" onmouseover=",
            capturedMessage.HtmlBody);

        resendMock.Verify(
            x => x.EmailSendAsync(
                It.IsAny<EmailMessage>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
