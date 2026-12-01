
using DigitalHeroes.UrlAudit.Api.Models;
using DigitalHeroes.UrlAudit.Api.Services;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using System.Text;

namespace DigitalHeroes.UrlAudit.Tests;

public class RazorpayServiceTests
{
    private const string TestSecret =
        "test-secret-for-unit-tests-only";

    private const string TestWebhookSecret =
        "test-webhook-secret";

    private static RazorpayService CreateService()
    {
        var options = Options.Create(new RazorpayOptions
        {
            KeyId = "test-key-id",
            KeySecret = TestSecret,
            WebhookSecret = TestWebhookSecret
        });

        return new RazorpayService(options);
    }

    [Fact]
    public void VerifyPaymentSignature_WithValidSignature_ReturnsTrue()
    {
        var service = CreateService();

        const string orderId = "order_test123";
        const string paymentId = "pay_test123";

        var signature = CreateHmacSignature(
            $"{orderId}|{paymentId}",
            TestSecret);

        Assert.True(service.VerifyPaymentSignature(
            orderId,
            paymentId,
            signature));
    }

    [Fact]
    public void VerifyPaymentSignature_WithUppercaseSignature_ReturnsTrue()
    {
        var service = CreateService();

        var signature = CreateHmacSignature(
            "order_test123|pay_test123",
            TestSecret).ToUpperInvariant();

        Assert.True(service.VerifyPaymentSignature(
            "order_test123",
            "pay_test123",
            signature));
    }

    [Fact]
    public void VerifyPaymentSignature_WithInvalidSignature_ReturnsFalse()
    {
        var service = CreateService();

        Assert.False(service.VerifyPaymentSignature(
            "order_test123",
            "pay_test123",
            "invalid-signature"));
    }

    [Theory]
    [InlineData("", "pay_test123", "signature")]
    [InlineData("order_test123", "", "signature")]
    [InlineData("order_test123", "pay_test123", "")]
    public void VerifyPaymentSignature_WithMissingInputs_ReturnsFalse(
        string orderId,
        string paymentId,
        string signature)
    {
        var service = CreateService();

        Assert.False(service.VerifyPaymentSignature(
            orderId,
            paymentId,
            signature));
    }

    [Fact]
    public void VerifyPaymentSignature_WithNullInputs_ReturnsFalse()
    {
        var service = CreateService();

        Assert.False(service.VerifyPaymentSignature(
            null!,
            "pay_test123",
            "signature"));

        Assert.False(service.VerifyPaymentSignature(
            "order_test123",
            null!,
            "signature"));

        Assert.False(service.VerifyPaymentSignature(
            "order_test123",
            "pay_test123",
            null!));
    }

    [Theory]
    [InlineData("xyz")]
    [InlineData("1234")]
    [InlineData("001122334455")]
    public void VerifyPaymentSignature_WithMalformedSignature_ReturnsFalse(
        string signature)
    {
        var service = CreateService();

        Assert.False(service.VerifyPaymentSignature(
            "order_test123",
            "pay_test123",
            signature));
    }

    [Fact]
    public void VerifyPaymentSignature_WithMissingSecret_ThrowsException()
    {
        var options = Options.Create(new RazorpayOptions
        {
            KeyId = "test-key-id",
            KeySecret = "",
            WebhookSecret = TestWebhookSecret
        });

        var service = new RazorpayService(options);

        Assert.Throws<InvalidOperationException>(() =>
            service.VerifyPaymentSignature(
                "order_test123",
                "pay_test123",
                "signature"));
    }

    [Fact]
    public void VerifyWebhookSignature_WithValidSignature_ReturnsTrue()
    {
        var service = CreateService();

        const string payload =
            """{"event":"payment.captured","id":"evt_test123"}""";

        var signature = CreateHmacSignature(
            payload,
            TestWebhookSecret);

        Assert.True(service.VerifyWebhookSignature(
            payload,
            signature,
            TestWebhookSecret));
    }

    [Fact]
    public void VerifyWebhookSignature_WithUppercaseSignature_ReturnsTrue()
    {
        var service = CreateService();

        const string payload = """{"event":"payment.captured"}""";

        var signature = CreateHmacSignature(
            payload,
            TestWebhookSecret).ToUpperInvariant();

        Assert.True(service.VerifyWebhookSignature(
            payload,
            signature,
            TestWebhookSecret));
    }

    [Fact]
    public void VerifyWebhookSignature_WithInvalidSignature_ReturnsFalse()
    {
        var service = CreateService();

        Assert.False(service.VerifyWebhookSignature(
            """{"event":"payment.captured"}""",
            "invalid-signature",
            TestWebhookSecret));
    }

    [Theory]
    [InlineData("invalid-signature")]
    [InlineData("xyz123")]
    [InlineData("123")]
    public void VerifyWebhookSignature_WithMalformedSignature_ReturnsFalse(
    string signature)
    {
        var service = CreateService();

        Assert.False(service.VerifyWebhookSignature(
            """{"event":"payment.captured"}""",
            signature,
            TestWebhookSecret));
    }


    [Fact]
    public void VerifyWebhookSignature_WithMissingInputs_ReturnsFalse()
    {
        var service = CreateService();

        Assert.False(service.VerifyWebhookSignature(
            "",
            "signature",
            TestWebhookSecret));

        Assert.False(service.VerifyWebhookSignature(
            "payload",
            "",
            TestWebhookSecret));

        Assert.False(service.VerifyWebhookSignature(
            "payload",
            "signature",
            ""));
    }

    [Fact]
    public void VerifyWebhookSignature_WithNullInputs_ReturnsFalse()
    {
        var service = CreateService();

        Assert.False(service.VerifyWebhookSignature(
            null!,
            "signature",
            TestWebhookSecret));

        Assert.False(service.VerifyWebhookSignature(
            "payload",
            null!,
            TestWebhookSecret));

        Assert.False(service.VerifyWebhookSignature(
            "payload",
            "signature",
            null!));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1.001)]
    [InlineData(21474836.48)]
    public void CreateOrder_WithInvalidAmount_ThrowsException(
        decimal amount)
    {
        var service = CreateService();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            service.CreateOrder(amount, "receipt_test123"));
    }

    [Fact]
    public void CreateOrder_WithMissingReceipt_ThrowsException()
    {
        var service = CreateService();

        Assert.Throws<ArgumentException>(() =>
            service.CreateOrder(199m, ""));
    }

    [Fact]
    public void CreateOrder_WithReceiptLongerThan40Characters_ThrowsException()
    {
        var service = CreateService();

        var receipt = new string('a', 41);

        Assert.Throws<ArgumentException>(() =>
            service.CreateOrder(199m, receipt));
    }

    private static string CreateHmacSignature(
        string payload,
        string secret)
    {
        using var hmac = new HMACSHA256(
            Encoding.UTF8.GetBytes(secret));

        var hash = hmac.ComputeHash(
            Encoding.UTF8.GetBytes(payload));

        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
