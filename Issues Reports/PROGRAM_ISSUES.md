# Non-security and non-performance issues found (focus: Program.cs)

This file lists functional, correctness, concurrency, and maintainability issues discovered in the solution (excluding security and performance items), plus short suggested fixes.

1. ChargeStore: non-thread-safe use of LinkedList<Charge>
   - Problem: LinkedList<Charge> instances are stored inside ConcurrentDictionary and are mutated (AddLast, Remove) without synchronization. Concurrent access can corrupt the linked list or cause race conditions.
   - Suggestion: Replace per-email LinkedList with a thread-safe collection (ConcurrentQueue/ConcurrentBag/Immutable collections) or protect each list with a dedicated lock. Prefer immutable snapshots or use ConcurrentDictionary<string, ImmutableArray<Charge>> updated atomically.

2. ChargeStore: duplicate keys and inconsistent insertion-order tracking
   - Problem: Save always appends the idempotency key to _insertionOrder without checking for existing keys, producing duplicate entries. EvictLRU only removes the first occurrence, which can lead to inconsistent state and ineffective eviction.
   - Suggestion: Prevent duplicate keys in _insertionOrder (track membership with a HashSet or check _byKey.ContainsKey before adding). Consider using a single concurrent queue for insertion order or an ordered, deduplicating structure.

3. ChargeStore: overwriting existing entries without cleaning previous references
   - Problem: When an existing idempotency key is saved again (or same customer creates multiple charges), old references may remain in the per-email lists and insertion order, causing duplicates and incorrect counts.
   - Suggestion: On update, remove the old charge instance from the email list and avoid appending duplicate keys. Alternatively, treat Save as idempotent (no-op if key exists) and return the existing entry.

4. ChargeStore: EvictLRU may leave inconsistent state when removals fail
   - Problem: EvictLRU removes the oldest key from insertion order and then tries to remove from _byKey; if TryRemove fails (concurrent removal), the method doesn't retry or reconcile, leading to drift between structures.
   - Suggestion: Make eviction loop until an actual removal occurs or coordinate eviction under a single lock that protects all related structures.

5. ChargeStore: enumeration and LINQ over LinkedList without concurrency control
   - Problem: FindByEmail enumerates and calls Count on a LinkedList that may be mutated concurrently, causing incorrect totals or exceptions.
   - Suggestion: Return a snapshot (e.g., ToList()) under a lock, or use a thread-safe collection/immutable snapshot for enumeration.

6. Background / logging uses Console instead of ILogger
   - Problem: AuditLog and BackgroundTaskService write to Console/Error directly. This bypasses the ASP.NET Core logging pipeline and makes filtering/testing harder.
   - Suggestion: Inject and use ILogger<T> in BackgroundTaskService and AuditLog classes; emit structured logs rather than plain Console.WriteLine.

7. Minimal API: limited request validation on ChargeRequest
   - Problem: MapPost only checks IdempotencyKey. Other fields (Amount, Currency, CustomerEmail, CardTokenReference) lack validation (e.g., non-positive amounts, missing currency, invalid email).
   - Suggestion: Add validation attributes on ChargeRequest or validate in the endpoint (e.g., Amount > 0, required fields, email format). Consider using FluentValidation or a validation filter for consistent responses.

8. MapPost: unhandled exceptions from payment processor
   - Problem: PaymentProcessor.ChargeAsync is called without try/catch; a failure will propagate and return a 500 without preserving idempotency semantics or providing a friendly error.
   - Suggestion: Wrap payment processing in try/catch, return a suitable error result, and ensure the store is only updated after a successful charge. Consider retry/backoff for transient provider errors.

9. Mixed-language comment in codebase
   - Problem: A Portuguese comment appears in Program.cs ("Enfileira o log..."). This is minor but reduces consistency for teams that expect English comments.
   - Suggestion: Standardize comments and log messages to English (or the team's chosen language).

10. Minimal API: implicit model-binding nullability assumptions
	- Problem: ChargeRequest properties are non-nullable. If the client omits fields or sends nulls, model binding may permit null values and some code assumes non-null.
	- Suggestion: Either make DTO properties nullable and validate explicitly, or add [Required] and other attributes and rely on validation to return 400.

11. BackgroundTaskQueue: no maximum capacity or backpressure
	- Problem: The queue is unbounded; a flurry of requests can enqueue many background items consuming memory. (Not a performance fix request, but a correctness/robustness concern.)
	- Suggestion: Add an optional bounded capacity with rejection/backpressure strategy or at least metrics/monitoring for queue size.

12. Eventual consistency between multiple internal collections
	- Problem: Charge data is duplicated across several collections (_byKey, _byId, _byEmail, _insertionOrder) and updates/removals must maintain invariants. Current code manipulates these structures separately, making correctness fragile under concurrency.
	- Suggestion: Reduce duplication by keeping a primary store and derive secondary indices on demand, or encapsulate multi-structure updates inside synchronized operations ensuring atomicity.

---

If you want, I can implement one or more of the suggested fixes (for example: make ChargeStore thread-safe by replacing per-email LinkedList with ImmutableArray and atomic updates, add request validation to the POST endpoint, and switch Console writes to ILogger). Tell me which fixes to apply and I will produce the code changes.
