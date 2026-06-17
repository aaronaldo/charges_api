# Performance Analysis Report: Charges API

## Critical Issues Identified

### 1. **MEMORY LEAK: Unbounded In-Memory Storage**
**Severity:** HIGH  
**Location:** `ChargeStore` class in `Program.cs`

**Problem:**
- The `_all` ConcurrentBag and both ConcurrentDictionaries (`_byKey` and `_byId`) have NO cleanup mechanism
- Every charge stored persists indefinitely in memory
- No eviction policy, TTL, or garbage collection strategy
- In production with millions of transactions, this will exhaust heap memory

**Evidence:**
```csharp
public class ChargeStore
{
	private readonly ConcurrentDictionary<string, Charge> _byKey = new();
	private readonly ConcurrentDictionary<string, Charge> _byId = new();
	private readonly ConcurrentBag<Charge> _all = new();  // ← NEVER CLEARED
}
```

**Impact:** 
- ~1 KB per Charge object
- 1 million charges = ~1 GB memory (plus GC overhead)
- Long-running service will eventually crash with OutOfMemoryException

**Recommendation:** Implement:
- Size-based eviction (max N items)
- Time-based expiration (LRU cache)
- Periodic cleanup task
- Consider moving to external database/cache with built-in eviction

---

### 2. **O(n) Email Search Performance Degradation**
**Severity:** HIGH  
**Location:** `ChargeStore.FindByEmail()` in `Program.cs`

**Problem:**
```csharp
public List<Charge> FindByEmail(string email)
{
	// This performs a FULL SCAN on _all ConcurrentBag
	return _all.Where(c => c.CustomerEmail == email).ToList();
}
```

- **Time Complexity:** O(n) where n = total charges stored
- No indexing on `CustomerEmail`
- Every search must scan entire bag
- ConcurrentBag is optimized for FIFO, not querying

**Benchmark Impact:**
- 100 charges: ~microseconds (negligible)
- 1,000 charges: ~milliseconds (noticeable)
- 100,000 charges: ~100+ milliseconds per query (problematic)
- 1,000,000 charges: ~1+ second per query (unacceptable)

**Impact:**
- Support team search features will slow down with data growth
- Potential to become primary performance bottleneck
- Under load, multiple concurrent searches could cause thread starvation

**Recommendation:**
- Create a secondary ConcurrentDictionary index: `_byEmail: ConcurrentDictionary<string, List<Charge>>`
- Maintain index on every Save operation
- Reduces complexity to O(1) lookup + O(k) where k = charges for that email

---

### 3. **Fire-and-Forget Async Logging Can Leak Task References**
**Severity:** MEDIUM  
**Location:** `/charges` POST endpoint

**Problem:**
```csharp
// Audit (don't block the response — we log asynchronously)
_ = audit.LogChargeAsync(charge, req.CustomerEmail);
```

- Fire-and-forget patterns with no await/Task tracking
- If logging fails silently, errors are swallowed
- Unobserved task exceptions can terminate process (depending on .NET version)
- No graceful degradation if audit service fails
- Can accumulate orphaned tasks in production

**Impact:**
- Uncaught exceptions in LogChargeAsync could crash the app
- No visibility into logging failures
- Violates observability best practices

**Recommendation:**
- Track background tasks with `BackgroundTaskQueue` pattern
- Add exception handlers and retry logic
- Log audit failures to separate error stream
- Or make it synchronous if audit failure is critical

---

### 4. **No Pagination on Search Results**
**Severity:** MEDIUM  
**Location:** `/customers/search` endpoint

**Problem:**
```csharp
app.MapGet("/customers/search", (string email, ChargeStore store) =>
{
	var results = store.FindByEmail(email);
	return Results.Ok(results);  // ← Returns ALL results unpagenated
});
```

- A customer with 100,000 charges returns all 100,000 objects in one response
- No limit or skip parameters
- Response payload could be multiple MB
- Client must deserialize entire result set
- Network transfer bloats request/response cycle

**Impact:**
- Network bandwidth waste
- Client memory exhaustion
- Slow response times
- OOM risk on mobile clients

**Recommendation:**
- Add `?skip=0&take=100` parameters
- Enforce maximum limit (e.g., max 1000 items)
- Return pagination metadata (hasMore, total count)

---

### 5. **ConcurrentBag Not Indexed for Queries**
**Severity:** MEDIUM  
**Location:** `ChargeStore._all` field

**Problem:**
- ConcurrentBag is LIFO/FIFO optimized, not query-optimized
- Internally uses thread-local stacks + local queues
- Every enumeration is slower than List
- No filtering capability without full enumeration
- Blocks threads during enumeration

**Impact:**
- Worse performance than List for FindByEmail
- Unnecessary contention on thread-local stacks
- Not the right data structure for analytics queries

**Recommendation:**
- Use ConcurrentDictionary or List with ReaderWriterLockSlim for queries
- Or consider CopyOnWriteList pattern for read-heavy scenarios

---

## Memory Usage Analysis

### Current Model (Per Charge):
```
Charge object: ~160 bytes
- Id (string): 20 chars ≈ 50 bytes
- Amount (decimal): 16 bytes
- Currency (string): 3 chars ≈ 30 bytes
- CustomerEmail (string): ~50-100 bytes
- Status (string): 10 chars ≈ 30 bytes
- CreatedAt (DateTime): 8 bytes

Dictionary Entry overhead: ~40 bytes per entry (key + reference)
ConcurrentBag Entry overhead: ~40 bytes per entry
```

### Storage Overhead:
- _byKey entry: ~40 bytes overhead + key string + reference
- _byId entry: ~40 bytes overhead + reference
- _all entry: ~40 bytes overhead + reference
- **Total per charge in three collections: ~300-400 bytes of overhead alone**

### Scenario: 1 Million Charges
- Object size: ~160 MB
- Dictionary overhead (3 collections): ~120 MB
- String deduplication loss: ~50 MB
- **TOTAL: ~330 MB minimum, grows unbounded**

---

## Recommendations Priority

| Issue | Severity | Fix Time | Impact |
|-------|----------|----------|--------|
| Unbounded memory growth | CRITICAL | 2-4 hours | Memory exhaustion crashes |
| Email search O(n) | HIGH | 1-2 hours | Query performance degrades |
| Pagination missing | MEDIUM | 1 hour | Bandwidth waste, client OOM |
| Fire-and-forget logging | MEDIUM | 30 min | Silent failures |
| ConcurrentBag misuse | LOW | 30 min | Minor performance gain |

---

## Proposed Improvements

### Phase 1 (Immediate):
1. Add email index to ChargeStore
2. Implement size-based eviction (LRU with max 10K items)
3. Add pagination to /customers/search

### Phase 2 (Near-term):
1. Track background audit tasks properly
2. Add audit failure resilience
3. Consider moving to external cache (Redis) or database

### Phase 3 (Long-term):
1. Replace in-memory storage with persistent database
2. Implement proper audit trail with retry logic
3. Add monitoring/alerting for memory usage
