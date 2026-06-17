using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using ChargesApi;
using ChargesApi.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<ChargeStore>();
var paymentProcessorConfig = builder.Configuration["Payment:StripeApiKey"] ?? throw new InvalidOperationException("Payment:StripeApiKey not configured");
builder.Services.AddSingleton(new PaymentProcessor(paymentProcessorConfig));
builder.Services.AddSingleton<AuditLog>();
builder.Services.AddLogging();

// Background task queue for async logging (bounded to avoid unbounded memory growth)
builder.Services.AddSingleton<BackgroundTaskQueue>(sp => new BackgroundTaskQueue(capacity: 1000));
builder.Services.AddHostedService<BackgroundTaskService>();

builder.AddJwtAuthentication();

var app = builder.Build();

app.UseJwtAuthentication();

// ============================================================
//  Charges API — small payments service
// ============================================================

app.MapPost("/charges", async (ChargeRequest req, ChargeStore store, PaymentProcessor processor, AuditLog audit, BackgroundTaskQueue taskQueue, ILogger<Program> logger) =>
{
    // Validate request using DataAnnotations
    var validationResults = new List<ValidationResult>();
    var ctx = new ValidationContext(req);
    if (!Validator.TryValidateObject(req, ctx, validationResults, validateAllProperties: true))
    {
        return Results.BadRequest(new { errors = validationResults.Select(r => r.ErrorMessage) });
    }

    if (string.IsNullOrWhiteSpace(req.IdempotencyKey))
        return Results.BadRequest(new { error = "idempotencyKey is required" });

    if (!new EmailAddressAttribute().IsValid(req.CustomerEmail))
        return Results.BadRequest(new { error = "Invalid customerEmail format" });

    if (req.Amount <= 0)
        return Results.BadRequest(new { error = "Amount must be greater than zero" });

    if (string.IsNullOrWhiteSpace(req.Currency))
        return Results.BadRequest(new { error = "Currency is required" });

    // Idempotency: return existing if already processed
    if (store.TryGet(req.IdempotencyKey, out var existing))
    {
        return Results.Created($"/charges/{existing!.Id}", existing);
    }

    // Process payment with error handling
    Charge charge;
    try
    {
        charge = await processor.ChargeAsync(req);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Payment processing failed for idempotencyKey={Key}", req.IdempotencyKey);
        return Results.Json(new { error = "Payment provider error" }, statusCode: 502);
    }

    // Attempt to save; Save is idempotent and will not overwrite an existing key
    var saved = store.SaveIfNotExists(req.IdempotencyKey, charge);
    var returned = saved ? charge : store.GetById(charge.Id) ?? charge;

    // Enqueue audit log; do not let queue failures affect main request
    try
    {
        var enqueued = taskQueue.TryQueueBackgroundWorkItem(async token =>
        {
            try
            {
                await audit.LogChargeAsync(returned, req.CustomerEmail);
            }
            catch (Exception ex)
            {
                // Audit failures are non-fatal; log and continue
                logger.LogError(ex, "Audit logging failed for charge={ChargeId}", returned.Id);
            }
        });

        if (!enqueued)
        {
            logger.LogWarning("Audit log queue is full; skipping audit for charge={ChargeId}", returned.Id);
        }
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Failed to enqueue audit task for charge={ChargeId}", returned.Id);
    }

    return Results.Created($"/charges/{returned.Id}", returned);
}).RequireAuthorization();

app.MapGet("/charges/{id}", (string id, ChargeStore store) =>
{
    var charge = store.GetById(id);
    return charge is null ? Results.NotFound() : Results.Ok(charge);
}).RequireAuthorization();

app.MapGet("/customers/search", (ChargeStore store, string email, int skip = 0, int take = 100) =>
{
    if (!new EmailAddressAttribute().IsValid(email))
        return Results.BadRequest(new { error = "Invalid email format" });

    if (skip < 0) skip = 0;
    if (take < 1) take = 1;
    if (take > 1000) take = 1000;

    var (results, total) = store.FindByEmail(email, skip, take);

    return Results.Ok(new
    {
        data = results,
        pagination = new
        {
            skip,
            take,
            total,
            hasMore = (skip + take) < total
        }
    });
}).RequireAuthorization();

app.Run();

public partial class Program { }

// ============================================================
//  Domain
// ============================================================

public record ChargeRequest(
    [property: JsonPropertyName("idempotencyKey")] [Required] string IdempotencyKey,
    [property: JsonPropertyName("amount")] [Range(0.01, double.MaxValue, ErrorMessage = "Amount must be greater than zero")] decimal Amount,
    [property: JsonPropertyName("currency")] [Required] string Currency,
    [property: JsonPropertyName("customerEmail")] [Required] [EmailAddress] string CustomerEmail,
    [property: JsonPropertyName("cardTokenReference")] [Required] string CardTokenReference
);

public record Charge(
    string Id,
    decimal Amount,
    string Currency,
    string CustomerEmail,
    string Status,
    DateTime CreatedAt
);

// ============================================================
//  Store (simplified index to reduce concurrency complexity)
// ============================================================

public class ChargeStore
{
    private const int MaxCharges = 50_000;

    // Primary stores keyed by idempotency key and by charge id
    private readonly ConcurrentDictionary<string, Charge> _byKey = new();
    private readonly ConcurrentDictionary<string, Charge> _byId = new();
    private readonly ConcurrentQueue<string> _insertionOrder = new();

    public bool TryGet(string key, out Charge? charge) => _byKey.TryGetValue(key, out charge);

    // Attempts to save only if key does not already exist. Returns true if saved, false if already present.
    public bool SaveIfNotExists(string key, Charge charge)
    {
        if (_byKey.Count >= MaxCharges)
        {
            EvictLRU();
        }

        // Attempt to add; if another thread added the same key concurrently, do not overwrite
        if (_byKey.TryAdd(key, charge))
        {
            _byId.TryAdd(charge.Id, charge);
            _insertionOrder.Enqueue(key);
            return true;
        }

        return false;
    }

    public Charge? GetById(string id) => _byId.TryGetValue(id, out var c) ? c : null;

    // Simple filtered search across the primary index. This avoids a separate per-email index and the concurrency hazards it created.
    public (List<Charge> Results, int Total) FindByEmail(string email, int skip = 0, int take = 100)
    {
        if (take > 1000) take = 1000;
        if (skip < 0) skip = 0;

        var snapshot = _byId.Values.Where(c => string.Equals(c.CustomerEmail, email, StringComparison.OrdinalIgnoreCase)).ToList();
        var total = snapshot.Count;
        var results = snapshot.Skip(skip).Take(take).ToList();
        return (results, total);
    }

    private void EvictLRU()
    {
        // Dequeue until we find an idempotency key that still exists and remove it
        while (_byKey.Count >= MaxCharges && _insertionOrder.TryDequeue(out var candidateKey))
        {
            if (_byKey.TryRemove(candidateKey, out var removed))
            {
                _byId.TryRemove(removed.Id, out _);
                return;
            }

            // otherwise the key was already removed concurrently; continue to next
        }
    }

    public int GetStoreSize() => _byKey.Count;
}

// ============================================================
//  Payment processor
// ============================================================

public class PaymentProcessor
{
    private readonly string _stripeApiKey;

    public PaymentProcessor(string stripeApiKey)
    {
        _stripeApiKey = stripeApiKey ?? throw new ArgumentNullException(nameof(stripeApiKey));
    }

    public async Task<Charge> ChargeAsync(ChargeRequest req)
    {
        // Simulate I/O with delay; real implementation would call Stripe SDK and handle errors explicitly
        await Task.Delay(250);

        var id = "ch_" + Guid.NewGuid().ToString("N")[..16];
        return new Charge(
            Id: id,
            Amount: req.Amount,
            Currency: req.Currency,
            CustomerEmail: req.CustomerEmail,
            Status: "succeeded",
            CreatedAt: DateTime.UtcNow
        );
    }
}
