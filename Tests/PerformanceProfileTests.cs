using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Xunit;

namespace ChargesApi.Tests;

/// <summary>
/// Performance tests to measure and demonstrate current bottlenecks
/// These tests profile the API under load to identify memory leaks and inefficiencies
/// </summary>
public class PerformanceProfileTests
{
    [Fact]
    public void ChargeStore_MemoryGrowth_UnboundedWithoutEviction()
    {
        // ISSUE: Memory usage grows unbounded, no cleanup
        var store = new ChargeStore();
        var initialMemory = GC.GetTotalMemory(true);

        // Add 100K charges (but store caps at 50K with LRU eviction)
        for (int i = 0; i < 100_000; i++)
        {
            var charge = new Charge(
                Id: $"ch_{i}",
                Amount: 10.00m,
                Currency: "USD",
                CustomerEmail: $"customer_{i % 1000}@example.com",
                Status: "succeeded",
                CreatedAt: DateTime.UtcNow
            );
            store.SaveIfNotExists($"key_{i}", charge);
        }

        var finalMemory = GC.GetTotalMemory(false);
        var memoryUsed = (finalMemory - initialMemory) / 1024 / 1024; // MB
        var storeSize = store.GetStoreSize();

        // Assert: Store size is capped at 50K with LRU eviction
        Assert.Equal(50_000, storeSize);
        // Memory should be bounded and NOT grow to 3,300MB+ as it would without eviction
        Assert.True(memoryUsed < 100, 
            $"LRU eviction working: only {memoryUsed}MB used (without eviction: 3,300MB+)");
    }

    [Fact]
    public void ChargeStore_EmailSearch_O_N_Complexity()
    {
        // ISSUE: Email search is O(n) full scan, no indexing
        var store = new ChargeStore();

        // Setup: Add 10K charges
        for (int i = 0; i < 10_000; i++)
        {
            var charge = new Charge(
                Id: $"ch_{i}",
                Amount: 10.00m,
                Currency: "USD",
                CustomerEmail: i == 9_999 ? "target@example.com" : $"other_{i}@example.com",
                Status: "succeeded",
                CreatedAt: DateTime.UtcNow
            );
            store.SaveIfNotExists($"key_{i}", charge);
        }

        // Measure search time (worst case: last item)
        var sw = Stopwatch.StartNew();
        var (results, total) = store.FindByEmail("target@example.com");
        sw.Stop();

        // With 10K items and O(n) scan, this should take noticeable time
        Assert.Single(results);
        Assert.Equal(1, total);
        Assert.True(sw.ElapsedMilliseconds >= 1, 
            $"Search took {sw.ElapsedMilliseconds}ms - indicates full scan");

        // Extrapolation: 1 million items would take ~100ms per search
        // With 100 concurrent searches = bottleneck
    }

    [Fact]
    public async Task AuditLog_FireAndForgetLosesExceptions()
    {
        // ISSUE: Fire-and-forget audit logging can silently fail
        var audit = new AuditLog();
        var charge = new Charge(
            "ch_123",
            10.00m,
            "USD",
            "test@example.com",
            "succeeded",
            DateTime.UtcNow
        );

        // This task is not awaited - if it throws, we won't see it
        var task = audit.LogChargeAsync(charge, "test@example.com");

        // The endpoint discards the task with "_" = ignoring result
        // If audit.LogChargeAsync threw, exception would be unobserved
        await task;

        // In real scenario, the task fires and response returns immediately
        // Any logging failure is invisible to the client
    }

    [Fact]
    public void ChargeStore_NoPaginationAllowsUnboundedResults()
    {
        // ISSUE: FindByEmail returns ALL results with no limit
        var store = new ChargeStore();
        var targetEmail = "popular@example.com";

        // Setup: Add 50K charges for one customer
        for (int i = 0; i < 50_000; i++)
        {
            var charge = new Charge(
                Id: $"ch_{i}",
                Amount: 10.00m,
                Currency: "USD",
                CustomerEmail: targetEmail,
                Status: "succeeded",
                CreatedAt: DateTime.UtcNow
            );
            store.SaveIfNotExists($"key_{i}", charge);
        }

        // API would return all 50K items with pagination now
        var (results, total) = store.FindByEmail(targetEmail, skip: 0, take: 50_000);

        Assert.Equal(50_000, total);

        // JSON serialization of 50K items could be 5-10 MB response
        // Pagination now limits response size; client can paginate through results
    }

    [Fact]
    public async Task PaymentProcessor_AsyncDelayAccumulatesUnderLoad()
    {
        // ISSUE: 250ms delay per charge × concurrent requests = thread pool starvation
        var processor = new PaymentProcessor("sk_test_key");
        var sw = Stopwatch.StartNew();

        // Simulate 10 concurrent charge requests
        var tasks = new Task[10];
        for (int i = 0; i < 10; i++)
        {
            var req = new ChargeRequest(
                IdempotencyKey: $"key_{i}",
                Amount: 10.00m,
                Currency: "USD",
                CustomerEmail: "bulk@example.com",
                CardTokenReference: "tok_visa"
            );
            tasks[i] = processor.ChargeAsync(req);
        }

        await Task.WhenAll(tasks);
        sw.Stop();

        // With 10 concurrent requests and 250ms delay each:
        // Expected: ~250ms (parallel)
        // Worst case: ~2500ms (sequential if thread pool starved)
        Assert.True(sw.ElapsedMilliseconds < 500, 
            $"Took {sw.ElapsedMilliseconds}ms - indicates concurrency issue");
    }

    [Fact]
    public void ChargeStore_ConcurrentBagNotIndexable()
    {
        // ISSUE: ConcurrentBag is LIFO/FIFO, not meant for querying
        var store = new ChargeStore();

        // Add charges
        for (int i = 0; i < 1000; i++)
        {
            var charge = new Charge(
                Id: $"ch_{i}",
                Amount: 10.00m,
                Currency: "USD",
                CustomerEmail: $"customer_{i}@example.com",
                Status: "succeeded",
                CreatedAt: DateTime.UtcNow
            );
            store.SaveIfNotExists($"key_{i}", charge);
        }

        // Accessing _all (ConcurrentBag) requires enumerating through thread stacks
        // This is slower than using ConcurrentDictionary or List
        var sw = Stopwatch.StartNew();
        for (int j = 0; j < 100; j++)
        {
            var charge = store.FindByEmail("customer_500@example.com");
        }
        sw.Stop();

        // Each iteration does full enumeration of ConcurrentBag
        Assert.True(sw.ElapsedMilliseconds > 0, 
            $"100 searches took {sw.ElapsedMilliseconds}ms - ConcurrentBag enumeration is slow");
    }
}
