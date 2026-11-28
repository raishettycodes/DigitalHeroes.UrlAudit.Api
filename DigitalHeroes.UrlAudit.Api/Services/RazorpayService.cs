
using DigitalHeroes.UrlAudit.Api.Models;
using Microsoft.Extensions.Options;
using Razorpay.Api;
using System.Security.Cryptography;
using System.Text;

namespace DigitalHeroes.UrlAudit.Api.Services;

public class RazorpayService
{
    private readonly RazorpayOptions _options;

    public RazorpayService(IOptions<RazorpayOptions> options)
    {
        _options = options.Value;
    }

    public virtual (string OrderId, int AmountInPaise) CreateOrder(
        decimal amount,
        string receipt)
    {
        if (string.IsNullOrWhiteSpace(_options.KeyId) ||
            string.IsNullOrWhiteSpace(_options.KeySecret))
        {
            throw new InvalidOperationException(
                "Razorpay configuration is missing.");
        }

        if (amount <= 0 ||
            amount > int.MaxValue / 100m ||
            amount * 100m != decimal.Truncate(amount * 100m))
        {
            throw new ArgumentOutOfRangeException(
                nameof(amount),
                "Amount must be positive and representable in paise.");
        }

        if (string.IsNullOrWhiteSpace(receipt) ||
            receipt.Length > 40)
        {
            throw new ArgumentException(
                "Receipt must contain between 1 and 40 characters.",
                nameof(receipt));
        }

        var amountInPaise = checked((int)(amount * 100m));

        var client = new RazorpayClient(
            _options.KeyId,
            _options.KeySecret);

        var orderData = new Dictionary<string, object>
        {
            { "amount", amountInPaise },
            { "currency", "INR" },
            { "receipt", receipt },
            { "payment_capture", 1 }
        };

        var order = client.Order.Create(orderData);
        var orderId = order["id"]?.ToString();

        if (string.IsNullOrWhiteSpace(orderId))
        {
            throw new InvalidOperationException(
                "Razorpay did not return an order ID.");
        }

        return (orderId, amountInPaise);
    }

    public bool VerifyPaymentSignature(
        string orderId,
        string paymentId,
        string signature)
    {
        if (string.IsNullOrWhiteSpace(_options.KeySecret))
        {
            throw new InvalidOperationException(
                "Razorpay configuration is missing.");
        }

        if (string.IsNullOrWhiteSpace(orderId) ||
            string.IsNullOrWhiteSpace(paymentId) ||
            string.IsNullOrWhiteSpace(signature))
        {
            return false;
        }

        return VerifyHmac(
            $"{orderId}|{paymentId}",
            signature,
            _options.KeySecret);
    }

    public virtual Razorpay.Api.Payment FetchPayment(
        string paymentId)
    {
        if (string.IsNullOrWhiteSpace(_options.KeyId) ||
            string.IsNullOrWhiteSpace(_options.KeySecret))
        {
            throw new InvalidOperationException(
                "Razorpay configuration is missing.");
        }

        if (string.IsNullOrWhiteSpace(paymentId))
        {
            throw new ArgumentException(
                "Payment ID is required.",
                nameof(paymentId));
        }

        var client = new RazorpayClient(
            _options.KeyId,
            _options.KeySecret);

        return client.Payment.Fetch(paymentId);
    }

    public bool VerifyWebhookSignature(
        string payload,
        string signature,
        string webhookSecret)
    {
        if (string.IsNullOrWhiteSpace(payload) ||
            string.IsNullOrWhiteSpace(signature) ||
            string.IsNullOrWhiteSpace(webhookSecret))
        {
            return false;
        }

        return VerifyHmac(payload, signature, webhookSecret);
    }

    private static bool VerifyHmac(
        string payload,
        string signature,
        string secret)
    {
        try
        {
            var suppliedSignature =
                Convert.FromHexString(signature);

            if (suppliedSignature.Length != 32)
            {
                return false;
            }

            using var hmac = new HMACSHA256(
                Encoding.UTF8.GetBytes(secret));

            var expectedSignature = hmac.ComputeHash(
                Encoding.UTF8.GetBytes(payload));

            return CryptographicOperations.FixedTimeEquals(
                expectedSignature,
                suppliedSignature);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
