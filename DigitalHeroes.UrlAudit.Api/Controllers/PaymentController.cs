using DigitalHeroes.UrlAudit.Api.Configuration;
using DigitalHeroes.UrlAudit.Api.Data;
using DigitalHeroes.UrlAudit.Api.Models;
using DigitalHeroes.UrlAudit.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Npgsql;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging;

namespace DigitalHeroes.UrlAudit.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class PaymentController : ControllerBase
{
    private readonly UrlAuditDbContext _context;
    private readonly RazorpayService _razorpayService;
    private readonly RazorpayOptions _razorpayOptions;
    private readonly ILogger<PaymentController> _logger;

    public PaymentController(
        UrlAuditDbContext context,
        RazorpayService razorpayService,
        IOptions<RazorpayOptions> razorpayOptions,
         ILogger<PaymentController> logger)
    {
        _context = context;
        _razorpayService = razorpayService;
        _razorpayOptions = razorpayOptions.Value;
         _logger = logger;
    }

    [HttpPost("create-order")]
    [EnableRateLimiting("FixedPolicy")]
    public async Task<IActionResult> CreateOrder(
        [FromBody] CreatePaymentOrderRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Plan))
        {
            return BadRequest(new
            {
                message = "Plan is required."
            });
        }

        var plan = PlanDefinitions.Plans.Values
            .FirstOrDefault(p =>
                string.Equals(
                    p.Name,
                    request.Plan.Trim(),
                    StringComparison.OrdinalIgnoreCase));

        if (plan == null)
        {
            return BadRequest(new
            {
                message = "Invalid subscription plan."
            });
        }

        if (plan.MonthlyPrice <= 0)
        {
            return BadRequest(new
            {
                message = "A payment is not required for this plan."
            });
        }

        var userIdClaim = User.FindFirstValue(
            ClaimTypes.NameIdentifier);

        if (!int.TryParse(userIdClaim, out var userId))
        {
            return Unauthorized();
        }

        var receipt =
            $"dh_{userId}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";

        var order = _razorpayService.CreateOrder(
            plan.MonthlyPrice,
            receipt);

        var payment = new Payment
        {
            UserId = userId,
            Plan = plan.Name,
            Amount = plan.MonthlyPrice,
            Currency = "INR",
            Provider = "Razorpay",
            OrderId = order.OrderId,
            Status = "Created"
        };

        _context.Payments.Add(payment);

        await _context.SaveChangesAsync();

        return Ok(new CreatePaymentOrderResponse
        {
            KeyId = _razorpayOptions.KeyId,
            OrderId = order.OrderId,
            Plan = plan.Name,
            Amount = plan.MonthlyPrice,
            Currency = "INR"
        });
    }

    [HttpPost("verify")]
    [EnableRateLimiting("FixedPolicy")]
    public async Task<IActionResult> VerifyPayment(
        [FromBody] VerifyPaymentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Plan) ||
            string.IsNullOrWhiteSpace(request.RazorpayOrderId) ||
            string.IsNullOrWhiteSpace(request.RazorpayPaymentId) ||
            string.IsNullOrWhiteSpace(request.RazorpaySignature))
        {
            return BadRequest(new
            {
                message = "Payment verification details are required."
            });
        }

        var userIdClaim = User.FindFirstValue(
            ClaimTypes.NameIdentifier);

        if (!int.TryParse(userIdClaim, out var userId))
        {
            return Unauthorized();
        }

        var payment = await _context.Payments
    .AsNoTracking()
    .FirstOrDefaultAsync(p =>
        p.UserId == userId &&
        p.OrderId == request.RazorpayOrderId &&
        p.Provider == "Razorpay");

        if (payment == null)
        {
            return NotFound(new
            {
                message = "Payment order not found."
            });
        }

        if (payment.Status == "Paid")
        {
            if (string.Equals(
                    payment.PaymentId,
                    request.RazorpayPaymentId,
                    StringComparison.Ordinal))
            {
                return Ok(new
                {
                    success = true,
                    message = "Payment has already been verified.",
                    plan = payment.Plan,
                    paymentId = payment.PaymentId
                });
            }

            return Conflict(new
            {
                message = "Payment order has already been verified with a different payment."
            });
        }

        if (!string.Equals(
                payment.Plan,
                request.Plan.Trim(),
                StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new
            {
                message = "Payment plan does not match the order."
            });
        }

        // 1. Verify the Razorpay signature.
        var isValidSignature =
            _razorpayService.VerifyPaymentSignature(
                request.RazorpayOrderId,
                request.RazorpayPaymentId,
                request.RazorpaySignature);

        if (!isValidSignature)
        {
            _logger.LogWarning(
                "Invalid payment signature submitted for OrderId {OrderId}",
                request.RazorpayOrderId);

            return BadRequest(new
            {
                message = "Invalid payment signature."
            });
        }

        // 2. Fetch the payment directly from Razorpay.
        Razorpay.Api.Payment razorpayPayment;

        try
        {
            razorpayPayment =
                _razorpayService.FetchPayment(
                    request.RazorpayPaymentId);
        }
        catch
        {
            return StatusCode(
                StatusCodes.Status502BadGateway,
                new
                {
                    message =
                        "Unable to verify payment status with Razorpay."
                });
        }

        // 3. Verify the payment ID.
        var razorpayPaymentId =
            razorpayPayment["id"]?.ToString();

        if (!string.Equals(
                razorpayPaymentId,
                request.RazorpayPaymentId,
                StringComparison.Ordinal))
        {
            return BadRequest(new
            {
                message = "Payment ID does not match Razorpay."
            });
        }

        // 4. Verify the order ID.
        var razorpayOrderId =
            razorpayPayment["order_id"]?.ToString();

        if (!string.Equals(
                razorpayOrderId,
                request.RazorpayOrderId,
                StringComparison.Ordinal))
        {
            return BadRequest(new
            {
                message = "Payment order does not match Razorpay."
            });
        }

        // 5. Verify the currency.
        var razorpayCurrency =
            razorpayPayment["currency"]?.ToString();

        if (!string.Equals(
                razorpayCurrency,
                payment.Currency,
                StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new
            {
                message = "Payment currency does not match the order."
            });
        }

        // 6. Verify the amount.
        var razorpayAmount =
            Convert.ToInt64(razorpayPayment["amount"]);

        var expectedAmountInPaise =
            (long)Math.Round(
                payment.Amount * 100,
                MidpointRounding.AwayFromZero);

        if (razorpayAmount != expectedAmountInPaise)
        {
            return BadRequest(new
            {
                message = "Payment amount does not match the order."
            });
        }

        // 7. Verify that Razorpay considers the payment captured.
        var razorpayStatus =
            razorpayPayment["status"]?.ToString();

        var captured =
            Convert.ToBoolean(razorpayPayment["captured"]);

        if (!captured ||
            !string.Equals(
                razorpayStatus,
                "captured",
                StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new
            {
                message = "Payment has not been captured."
            });
        }

        // 8. Find the requested subscription plan.
        var plan = PlanDefinitions.Plans.Values
            .FirstOrDefault(p =>
                string.Equals(
                    p.Name,
                    request.Plan.Trim(),
                    StringComparison.OrdinalIgnoreCase));

        if (plan == null)
        {
            return BadRequest(new
            {
                message = "Invalid subscription plan."
            });
        }



        // 9. Atomically claim the payment and activate the subscription.
        var paymentAlreadyVerified = false;
        var paymentConflict = false;

        var executionStrategy =
            _context.Database.CreateExecutionStrategy();

            await executionStrategy.ExecuteAsync(async () =>
            {
                // Reset per-attempt state and discard entities from any
                // previous execution-strategy attempt.
                paymentAlreadyVerified = false;
                paymentConflict = false;
                _context.ChangeTracker.Clear();

                await using var transaction =
                    await _context.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.Serializable);

                try
                {
                    var currentPayment = await _context.Payments
                        .AsNoTracking()
                        .FirstOrDefaultAsync(p =>
                            p.Id == payment.Id &&
                            p.UserId == userId &&
                            p.OrderId == request.RazorpayOrderId &&
                            p.Provider == "Razorpay");

                    if (currentPayment == null)
                    {
                        paymentConflict = true;
                        await transaction.RollbackAsync();
                        return;
                    }

                    // Another request may already have completed this payment.
                    if (currentPayment.Status == "Paid")
                    {
                        if (string.Equals(
                                currentPayment.PaymentId,
                                request.RazorpayPaymentId,
                                StringComparison.Ordinal))
                        {
                            paymentAlreadyVerified = true;
                            await transaction.CommitAsync();
                            return;
                        }

                        paymentConflict = true;
                        await transaction.RollbackAsync();
                        return;
                    }

                    if (currentPayment.Status != "Created")
                    {
                        paymentConflict = true;
                        await transaction.RollbackAsync();
                        return;
                    }

                    var paidAt = DateTime.UtcNow;

                    // Only one request can change Created to Paid.
                    var updatedRows = await _context.Payments
                        .Where(p =>
                            p.Id == payment.Id &&
                            p.UserId == userId &&
                            p.OrderId == request.RazorpayOrderId &&
                            p.Provider == "Razorpay" &&
                            p.Status == "Created")
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(
                                p => p.PaymentId,
                                request.RazorpayPaymentId)
                            .SetProperty(
                                p => p.Signature,
                                request.RazorpaySignature)
                            .SetProperty(
                                p => p.Status,
                                "Paid")
                            .SetProperty(
                                p => p.PaidAt,
                                paidAt));

                    if (updatedRows != 1)
                    {
                        var latestPayment = await _context.Payments
                            .AsNoTracking()
                            .FirstOrDefaultAsync(p =>
                                p.Id == payment.Id);

                        if (latestPayment?.Status == "Paid" &&
                            string.Equals(
                                latestPayment.PaymentId,
                                request.RazorpayPaymentId,
                                StringComparison.Ordinal))
                        {
                            paymentAlreadyVerified = true;
                            await transaction.CommitAsync();
                            return;
                        }

                        paymentConflict = true;
                        await transaction.RollbackAsync();
                        return;
                    }

                    // Only the request that claimed the payment reaches here.
                    var subscription = await _context.Subscriptions
                        .FirstOrDefaultAsync(s =>
                            s.UserId == userId);

                    if (subscription == null)
                    {
                        subscription = new Subscription
                        {
                            UserId = userId
                        };

                        _context.Subscriptions.Add(subscription);
                    }

                    subscription.Plan = plan.Name;
                    subscription.MonthlyPrice = plan.MonthlyPrice;
                    subscription.MonthlyAuditLimit = plan.MonthlyAuditLimit;

                    var now = DateTime.UtcNow;

                    var hasActiveFutureSubscription =
                        subscription.IsActive &&
                        subscription.Status == "Active" &&
                        subscription.EndDate.HasValue &&
                        subscription.EndDate.Value > now;

                    if (hasActiveFutureSubscription)
                    {
                        subscription.EndDate =
                            subscription.EndDate.Value.AddDays(30);
                    }
                    else
                    {
                        subscription.StartDate = now;
                        subscription.EndDate = now.AddDays(30);
                    }

                    subscription.IsActive = true;
                    subscription.Status = "Active";
                    subscription.PaymentProvider = "Razorpay";
                    subscription.ExternalSubscriptionId =
                        request.RazorpayPaymentId;
                    subscription.UpdatedAt = now;

                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });

        if (paymentConflict)
        {
            return Conflict(new
            {
                message =
                    "Payment order has already been processed with a different payment or status."
            });
        }

        return Ok(new
        {
            success = true,
            message = paymentAlreadyVerified
                ? "Payment has already been verified."
                : "Payment verified and subscription activated.",
            plan = plan.Name,
            paymentId = request.RazorpayPaymentId
        });

    }

    [AllowAnonymous]
    [HttpPost("webhook")]
    public async Task<IActionResult> Webhook()
    {
        using var reader = new StreamReader(Request.Body);
        var payload = await reader.ReadToEndAsync();

        var signature =
            Request.Headers["X-Razorpay-Signature"].FirstOrDefault();

        var eventId =
            Request.Headers["x-razorpay-event-id"].FirstOrDefault();

        if (string.IsNullOrWhiteSpace(signature) ||
            string.IsNullOrWhiteSpace(eventId))
        {
            return BadRequest(new
            {
                success = false,
                message = "Missing Razorpay webhook headers."
            });
        }
        _logger.LogInformation(
     "Razorpay webhook diagnostic: SecretConfigured={SecretConfigured}, SignaturePresent={SignaturePresent}, PayloadLength={PayloadLength}",
     !string.IsNullOrWhiteSpace(_razorpayOptions.WebhookSecret),
     !string.IsNullOrWhiteSpace(signature),
     payload.Length);
        // 1. Verify Razorpay webhook signature.
        if (!_razorpayService.VerifyWebhookSignature(
                payload,
                signature,
                _razorpayOptions.WebhookSecret))
        {
            return Unauthorized(new
            {
                success = false,
                message = "Invalid webhook signature."
            });
        }

        // 2. Parse Razorpay webhook payload.
        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(
                ex,
                "Invalid JSON in Razorpay webhook payload. EventId={EventId}",
                eventId);

            return BadRequest(new
            {
                success = false,
                message = "Invalid webhook JSON payload."
            });
        }

        using var parsedDocument = document;

        var root = parsedDocument.RootElement;

        var eventType =
            root.TryGetProperty("event", out var eventProperty)
                ? eventProperty.GetString() ?? "unknown"
                : "unknown";

        _logger.LogInformation(
            "Razorpay webhook received. EventId={EventId}, EventType={EventType}",
            eventId,
            eventType);

        // 3. Fast idempotency check.
        //
        // The authoritative check is repeated inside the
        // Serializable transaction below.
        var existingEvent =
            await _context.PaymentWebhookEvents
                .AsNoTracking()
                .FirstOrDefaultAsync(e =>
                    e.EventId == eventId);

        if (existingEvent?.Processed == true)
        {
            return Ok(new
            {
                success = true,
                message = "Webhook already processed."
            });
        }

        // 4. Only payment.captured requires payment processing.
        if (!string.Equals(
                eventType,
                "payment.captured",
                StringComparison.OrdinalIgnoreCase))
        {
            var nonPaymentStrategy =
                _context.Database.CreateExecutionStrategy();

            try
            {
                await nonPaymentStrategy.ExecuteAsync(async () =>
                {
                    _context.ChangeTracker.Clear();

                    await using var nonPaymentTransaction =
                        await _context.Database.BeginTransactionAsync(
                            System.Data.IsolationLevel.Serializable);

                    try
                    {
                        var nonPaymentEvent =
                            await _context.PaymentWebhookEvents
                                .FirstOrDefaultAsync(e =>
                                    e.EventId == eventId);

                        if (nonPaymentEvent == null)
                        {
                            nonPaymentEvent = new PaymentWebhookEvent
                            {
                                EventId = eventId,
                                EventType = eventType,
                                ReceivedAt = DateTime.UtcNow,
                                Processed = true
                            };

                            _context.PaymentWebhookEvents.Add(
                                nonPaymentEvent);
                        }
                        else if (!nonPaymentEvent.Processed)
                        {
                            nonPaymentEvent.Processed = true;
                        }

                        await _context.SaveChangesAsync();

                        await nonPaymentTransaction.CommitAsync();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(
                            ex,
                            "Razorpay non-payment webhook failed. EventId={EventId}",
                            eventId);

                        await nonPaymentTransaction.RollbackAsync();
                        throw;
                    }
                });
            }
            catch (Exception ex) when (IsUniqueConstraintViolation(ex))
            {
                _context.ChangeTracker.Clear();

                var processedEvent = await _context.PaymentWebhookEvents
                    .AsNoTracking()
                    .AnyAsync(e =>
                        e.EventId == eventId &&
                        e.Processed);

                if (!processedEvent)
                {
                    throw;
                }

                _logger.LogInformation(
                    "Duplicate non-payment webhook confirmed as processed. EventId={EventId}",
                    eventId);
            }

            return Ok(new
            {
                success = true,
                message = "Webhook received."
            });
        }

        // 5. Extract Razorpay payment details.
        if (!root.TryGetProperty(
                "payload",
                out var payloadElement) ||
            !payloadElement.TryGetProperty(
                "payment",
                out var paymentElement) ||
            !paymentElement.TryGetProperty(
                "entity",
                out var entity))
        {
            return BadRequest(new
            {
                success = false,
                message = "Invalid payment webhook payload."
            });
        }

        var razorpayPaymentId =
            entity.TryGetProperty(
                "id",
                out var paymentIdProperty)
                    ? paymentIdProperty.GetString()
                    : null;

        var razorpayOrderId =
            entity.TryGetProperty(
                "order_id",
                out var orderIdProperty)
                    ? orderIdProperty.GetString()
                    : null;

        if (string.IsNullOrWhiteSpace(razorpayPaymentId) ||
            string.IsNullOrWhiteSpace(razorpayOrderId))
        {
            return BadRequest(new
            {
                success = false,
                message = "Payment ID or Order ID is missing."
            });
        }

        // 6. Find our original payment record.
        var payment =
            await _context.Payments
               .FirstOrDefaultAsync(p =>
    p.OrderId == razorpayOrderId &&
    p.Provider == "Razorpay");

        _logger.LogInformation(
            "Webhook payment lookup. EventId={EventId}, OrderId={OrderId}, PaymentFound={PaymentFound}, PaymentStatus={PaymentStatus}, Plan={Plan}",
            eventId,
            razorpayOrderId,
            payment != null,
            payment?.Status,
            payment?.Plan);

        if (payment == null)
        {
            return NotFound(new
            {
                success = false,
                message = "Payment order not found."
            });
        }

        // 7. Verify the payment directly with Razorpay.
        Razorpay.Api.Payment razorpayPayment;

        try
        {
            razorpayPayment =
                _razorpayService.FetchPayment(
                    razorpayPaymentId);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Unable to fetch Razorpay payment. EventId={EventId}, PaymentId={PaymentId}",
                eventId,
                razorpayPaymentId);

            return StatusCode(
                StatusCodes.Status502BadGateway,
                new
                {
                    success = false,
                    message =
                        "Unable to verify payment with Razorpay."
                });
        }
        var fetchedPaymentId =
            razorpayPayment["id"]?.ToString();
        if (!string.Equals(
        fetchedPaymentId,
        razorpayPaymentId,
        StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "Razorpay fetched payment ID mismatch. EventId={EventId}",
                eventId);

            return BadRequest(new
            {
                success = false,
                message = "Payment ID mismatch."
            });
        }

        var fetchedOrderId =
            razorpayPayment["order_id"]?.ToString();

        var fetchedStatus =
            razorpayPayment["status"]?.ToString();

        var fetchedCurrency =
            razorpayPayment["currency"]?.ToString();

        if (!string.Equals(
                fetchedOrderId,
                payment.OrderId,
                StringComparison.Ordinal))
        {
            return BadRequest(new
            {
                success = false,
                message = "Payment order mismatch."
            });
        }

        if (!string.Equals(
                fetchedCurrency,
                payment.Currency,
                StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new
            {
                success = false,
                message = "Payment currency mismatch."
            });
        }

        if (!string.Equals(
                fetchedStatus,
                "captured",
                StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new
            {
                success = false,
                message = "Payment is not captured."
            });
        }

        // 8. Find the plan.
        var plan =
            PlanDefinitions.Plans.Values
                .FirstOrDefault(p =>
                    string.Equals(
                        p.Name,
                        payment.Plan,
                        StringComparison.OrdinalIgnoreCase));

        if (plan == null)
        {
            return BadRequest(new
            {
                success = false,
                message = "Invalid subscription plan."
            });
        }

        var fetchedAmount =
            Convert.ToInt64(
                razorpayPayment["amount"]);

        var expectedAmountInPaise =
            (long)Math.Round(
                payment.Amount * 100,
                MidpointRounding.AwayFromZero);

        if (fetchedAmount != expectedAmountInPaise)
        {
            return BadRequest(new
            {
                success = false,
                message = "Payment amount mismatch."
            });
        }

        // 9. Atomically:
        //    - resolve the webhook event
        //    - reload the payment
        //    - record payment
        //    - activate subscription
        //    - mark webhook processed
        //
        // Serializable prevents two concurrent requests with
        // the same EventId from both inserting the event.
        _logger.LogInformation(
            "Webhook entering payment transaction. EventId={EventId}, PaymentId={PaymentId}, PaymentStatus={PaymentStatus}, Plan={Plan}",
            eventId,
            razorpayPaymentId,
            payment.Status,
            payment.Plan);

        var paymentIdConflict = false;

        var executionStrategy =
     _context.Database.CreateExecutionStrategy();
        try
        {
            await executionStrategy.ExecuteAsync(async () =>
            {
                paymentIdConflict = false;
                _context.ChangeTracker.Clear();
                await using var transaction =
                    await _context.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.Serializable);

                try
                {
                    // 10. Re-check the webhook event inside the transaction.
                    var webhookEvent =
                        await _context.PaymentWebhookEvents
                            .FirstOrDefaultAsync(e =>
                                e.EventId == eventId);

                    if (webhookEvent?.Processed == true)
                    {
                        await transaction.CommitAsync();
                        return;
                    }

                    // Create the event only if it doesn't already exist.
                    if (webhookEvent == null)
                    {
                        webhookEvent = new PaymentWebhookEvent
                        {
                            EventId = eventId,
                            EventType = eventType,
                            ReceivedAt = DateTime.UtcNow,
                            Processed = false
                        };

                        _context.PaymentWebhookEvents.Add(webhookEvent);

                        _logger.LogInformation(
                            "Webhook event entity added. EventId={EventId}, EntityState={EntityState}",
                            eventId,
                            _context.Entry(webhookEvent).State);
                    }

                    webhookEvent.EventType = eventType;
                    webhookEvent.RazorpayPaymentId =
                        razorpayPaymentId;
                    webhookEvent.RazorpayOrderId =
                        razorpayOrderId;
                    webhookEvent.UserId =
                        payment.UserId;


                    // 11. Reload the payment inside the transaction.
                    var currentPayment = await _context.Payments
                        .AsNoTracking()
                        .FirstOrDefaultAsync(p =>
                            p.Id == payment.Id &&
                            p.Provider == "Razorpay" &&
                            p.OrderId == razorpayOrderId);

                    if (currentPayment == null)
                    {
                        paymentIdConflict = true;
                        await transaction.RollbackAsync();
                        return;
                    }

                    webhookEvent.UserId = currentPayment.UserId;

                    // 12. Handle an already-paid payment without renewing again.
                    if (currentPayment.Status == "Paid")
                    {
                        if (!string.Equals(
                                currentPayment.PaymentId,
                                razorpayPaymentId,
                                StringComparison.Ordinal))
                        {
                            paymentIdConflict = true;

                            _logger.LogWarning(
                                "Webhook payment ID conflict for OrderId {OrderId}.",
                                razorpayOrderId);

                            await transaction.RollbackAsync();
                            return;
                        }

                        webhookEvent.Processed = true;

                        await _context.SaveChangesAsync();
                        await transaction.CommitAsync();

                        return;
                    }

                    if (currentPayment.Status != "Created")
                    {
                        paymentIdConflict = true;
                        await transaction.RollbackAsync();
                        return;
                    }

                    // Atomically claim the payment.
                    // Only one request can change Created to Paid.
                    var paidAt = DateTime.UtcNow;

                    var updatedRows = await _context.Payments
                        .Where(p =>
                            p.Id == currentPayment.Id &&
                            p.Provider == "Razorpay" &&
                            p.OrderId == razorpayOrderId &&
                            p.Status == "Created")
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(p => p.PaymentId, razorpayPaymentId)
                            .SetProperty(p => p.Status, "Paid")
                            .SetProperty(p => p.PaidAt, paidAt));

                    if (updatedRows != 1)
                    {
                        var latestPayment = await _context.Payments
                            .AsNoTracking()
                            .FirstOrDefaultAsync(p =>
                                p.Id == currentPayment.Id);

                        if (latestPayment?.Status == "Paid" &&
                            string.Equals(
                                latestPayment.PaymentId,
                                razorpayPaymentId,
                                StringComparison.Ordinal))
                        {
                            webhookEvent.Processed = true;

                            await _context.SaveChangesAsync();
                            await transaction.CommitAsync();

                            return;
                        }

                        paymentIdConflict = true;
                        await transaction.RollbackAsync();
                        return;
                    }

                    // 13. Activate or update subscription.
                    var subscription =
                        await _context.Subscriptions
                            .FirstOrDefaultAsync(s =>
                                s.UserId == currentPayment.UserId);

                    if (subscription == null)
                    {
                        subscription = new Subscription
                        {
                            UserId = currentPayment.UserId
                        };

                        _context.Subscriptions.Add(subscription);
                    }

                    subscription.Plan =
                        plan.Name;

                    subscription.MonthlyPrice =
                        plan.MonthlyPrice;

                    subscription.MonthlyAuditLimit =
                        plan.MonthlyAuditLimit;

                    var now = DateTime.UtcNow;

                    var hasActiveFutureSubscription =
                        subscription.IsActive &&
                        subscription.Status == "Active" &&
                        subscription.EndDate.HasValue &&
                        subscription.EndDate.Value > now;

                    if (hasActiveFutureSubscription)
                    {
                        subscription.EndDate =
                            subscription.EndDate.Value.AddDays(30);
                    }
                    else
                    {
                        subscription.StartDate = now;
                        subscription.EndDate = now.AddDays(30);
                    }

                    subscription.IsActive = true;
                    subscription.Status = "Active";
                    subscription.PaymentProvider =
                        "Razorpay";

                    subscription.ExternalSubscriptionId =
                        razorpayPaymentId;

                    subscription.UpdatedAt =
                        DateTime.UtcNow;

                    // 14. Mark webhook processed.
                    webhookEvent.Processed = true;

                    _logger.LogInformation(
                        "Webhook SaveChanges starting. EventId={EventId}, WebhookEventState={WebhookEventState}",
                        eventId,
                        _context.Entry(webhookEvent).State);

                    await _context.SaveChangesAsync();

                    await transaction.CommitAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "WEBHOOK SAVE FAILED. EventId={EventId}, PaymentId={PaymentId}, OrderId={OrderId}",
                        eventId,
                        razorpayPaymentId,
                        razorpayOrderId);

                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }
        catch (Exception ex) when (IsUniqueConstraintViolation(ex))
        {
            _context.ChangeTracker.Clear();

            var processedEvent = await _context.PaymentWebhookEvents
                .AsNoTracking()
                .AnyAsync(e =>
                    e.EventId == eventId &&
                    e.Processed);

            if (!processedEvent)
            {
                throw;
            }

            _logger.LogInformation(
                "Duplicate payment webhook confirmed as processed. EventId={EventId}",
                eventId);
        }


        if (paymentIdConflict)
        {
            return Conflict(new
            {
                success = false,
                message = "This order has already been paid using a different payment."
            });
        }
        return Ok(new
        {
            success = true,
            message = "Payment webhook processed successfully."
        });
    }

    private static bool IsUniqueConstraintViolation(Exception exception)
    {
        const string eventIdIndexName =
            "IX_PaymentWebhookEvents_EventId";

        Exception? currentException = exception;

        while (currentException != null)
        {
            if (currentException is SqlException sqlException &&
                (sqlException.Number == 2601 ||
                 sqlException.Number == 2627))
            {
                foreach (SqlError error in sqlException.Errors)
                {
                    if (error.Message.Contains(
                        eventIdIndexName,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            if (currentException is PostgresException postgresException &&
                postgresException.SqlState ==
                    PostgresErrorCodes.UniqueViolation &&
                string.Equals(
                    postgresException.ConstraintName,
                    eventIdIndexName,
                    StringComparison.Ordinal))
            {
                return true;
            }

            currentException = currentException.InnerException;
        }

        return false;
    }

    [HttpGet("webhook-events")]
    public async Task<IActionResult> GetWebhookEvents()
    {
        var userIdClaim =
            User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(userIdClaim, out var userId))
        {
            return Unauthorized(new
            {
                success = false,
                message = "Invalid user identity."
            });
        }

        var events = await _context.PaymentWebhookEvents
            .Where(e => e.UserId == userId)
            .OrderByDescending(e => e.ReceivedAt)
            .Take(20)
            .Select(e => new
            {
                e.EventId,
                e.EventType,
                e.RazorpayPaymentId,
                e.RazorpayOrderId,
                e.ReceivedAt,
                e.Processed
            })
            .ToListAsync();


        return Ok(new
        {
            success = true,
            events
        });
    }
}
