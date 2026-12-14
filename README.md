# Store Order Intake Service

Makes the final accept or reject decision for each order OMS routes to a store, tracks committed
load per store and ship date, and publishes the decision.

## Run it

You need the .NET 10 SDK. Nothing else has to be installed.

```
dotnet run --project src/Intake.Service
```

On startup the service processes `data/order-messages.json` and logs one line per message. Then try:

- http://localhost:5266/stores/101/capacity/2026-11-23 (base schedule, fully booked)
- http://localhost:5266/stores/101/capacity/2026-11-27 (override)
- http://localhost:5266/stores/245/capacity/2026-11-24 (shut-off)

The database and the published events (`decisions.jsonl`) are in `src/Intake.Service/runtime/`.
State survives a restart, so a second run reports the decided messages as `Duplicate`. Delete that
folder to start fresh.

## Run the tests

```
dotnet test
```

## Where things are

| Path | Contents |
|---|---|
| `src/Intake.Domain` | Pure rules: capacity resolution, deadlines, decision, message validation |
| `src/Intake.Service` | SQLite, transactional processor, concurrent consumer, outbox publisher, read API |
| `tests/Intake.Tests` | Rule tests, concurrency tests on a real database, end-to-end host tests |
| `AGENTS.md`, `AI-NOTES.md` | AI instructions, prompts and verification notes |

## Outcome of every message

A test asserts this table (`Supplied_messages_produce_the_outcomes_listed_in_the_readme`).

| # | Message | Order | Outcome | Why |
|---|---|---|---|---|
| 1 | m-001 | O-1001 | **Accepted** | Store 101, Mon 11-23: load becomes 1 of 3 orders, 4 of 12 items |
| 2 | m-001 | O-1001 | Duplicate, ignored | Same message id; no new event |
| 3 | m-003 | O-1003 v2 | **Accepted** | Update arrived before its create, but carries the full order; load 2 orders, 9 items |
| 4 | m-004 | O-1003 v1 | Stale, ignored | Version 2 is already decided; no new event |
| 5 | m-005 | O-1004 | **Accepted** | Load 3 orders, 10 items |
| 6 | m-006 | O-1005 | **Rejected** `NO_ORDER_CAPACITY` | Would be a 4th order; items would still fit (11 of 12) |
| 7 | m-007 | O-1006 | **Rejected** `PAST_CUTOFF` | Sent 11:30 in Detroit; cutoff 11:00 |
| 8 | m-008 | O-2001 | **Rejected** `STORE_SHUT_OFF` `NO_ORDER_CAPACITY` `NO_ITEM_CAPACITY` | Ice storm beats the promo override; capacity is zero |
| 9 | m-009 | O-2002 | **Accepted** | Same UTC time of day as m-007, but 10:30 in Chicago |
| 10 | m-010 | O-1007 | **Rejected** `CARRIER_UNAVAILABLE` | PARCEL blackout on 11-26 |
| 11 | m-011 | O-0901 | **Rejected** `PAST_CUTOFF` | 15:30Z is 11:30 in Detroit, still on daylight time |
| 12 | m-012 | O-0902 | **Accepted** | 15:30Z is 10:30 in Detroit, after clocks changed on 11-01 |
| 13 | m-013 | O-2003 | **Rejected** `NO_ITEM_CAPACITY` | The schedule effective 11-30 allows 10 items; order has 12 |
| 14 | m-014 | O-1008 | **Accepted** | Black Friday override allows 20 items; order has 15 |
| 15 | m-015 | O-9999 | Invalid, dead-lettered | Unknown store 999 **and** quantity 0; no decision event |
| 16 | m-016 | O-1009 | **Rejected** `NO_ORDER_CAPACITY` `NO_ITEM_CAPACITY` | Capacity is shared across carriers: 4 of 3 orders, 14 of 12 items |

Totals: 6 accepted, 7 rejected, 1 duplicate, 1 stale, 1 invalid. 13 events published.

---

# Design notes

## Assumptions and questions for the product owner

| Situation | What I assumed | Question |
|---|---|---|
| Partial acceptance | All or nothing. No code or event describes a partial order. | Would customers prefer a split shipment to a re-route? |
| Update before its create | Decide it immediately, because it holds the full order. The late create is then stale. | Is an update always a full replacement, never a delta? |
| Update to an accepted order | Re-decide it as a replacement, not counting its own earlier load. | Should accepted orders get priority for the slot they hold? |
| Rejected update | The whole order is rejected and its earlier reservation is released. Keeping it would risk shipping twice once OMS re-routes. | What if the store has already started picking? |
| "Late" | Judged on `sentAt`, not arrival. Exactly at the cutoff is on time. | How long after the cutoff may a delayed message still be accepted? |
| Invalid messages | Dead-lettered with every error, and no `OrderRejected`, since none of the five codes fits. | Should OMS get an `INVALID` code so it can react without a person? |
| Unknown or unassigned carrier | A valid order, rejected with `CARRIER_UNAVAILABLE`. | - |
| Shut-off codes | All three codes, because a shut-off means zero capacity and every failing dimension is required. | Would OMS rather see only `STORE_SHUT_OFF`? |
| Who gets the last slot | First processed wins, not earliest `sentAt`. | Should any orders have priority? |
| Capacity cut after acceptance | Accepted orders stand; the API shows remaining as zero. | Should a shut-off reject accepted orders so OMS can re-route them? |
| Cancellations | Not in the contract, so dead-lettered as an unsupported type. | Will OMS send them? Without them, load is never freed. |
| No schedule covers the date | Zero capacity, reported as source `none`. | - |

## Key decisions and trade-offs

- **One transaction per message.** Duplicate check, version check, load read, decision, order, inbox
  row and event are committed together. SQLite's `BEGIN IMMEDIATE` takes the write lock *before* the
  load is read, so two orders cannot both take the last slot, even from two service instances.
- **Two checks for at-least-once delivery.** The message id catches redelivery. The order version
  catches out-of-order messages and the same version sent under a new id.
- **Load is calculated from accepted orders, not stored as a counter.** It cannot drift, and moving
  or rejecting an order needs no compensating update. The cost is a small indexed sum per decision.
- **Outbox for events.** A crash can repeat an event but never lose one. `eventId` (`orderId:vN`) is
  stable so OMS can ignore repeats.
- **Lanes by store.** Four consumers run in parallel, and each store keeps arrival order, so a replay
  gives the same answers. Correctness does not depend on this; the concurrency tests bypass the lanes.
- **SQLite.** It gives real transactions and restarts with no setup. The cost is one writer at a time
  for the whole database, so lanes overlap on parsing but queue to write. Fine here, not for a fleet.
- **`sentAt` is validated strictly.** A time without a UTC offset is invalid, because .NET would
  otherwise read it in the server's time zone and silently move the cutoff.
- **Left out:** Blazor page, authentication, configuration reload, metrics. The in-memory lanes are
  not durable; here the input file is replayed on restart, and in production the broker does that job.

## Azure target architecture

`OMS → Service Bus queue (sessions) → intake on Container Apps → Azure SQL (orders, inbox, outbox) → publisher → Service Bus topic → OMS`

| Choice | Why it fits | Rejected alternative |
|---|---|---|
| **Messaging:** Service Bus queue, session id = store id | Gives ordered processing per store, parallelism across stores, and built-in dead-lettering. | **Event Hubs:** built for streams; no per-message settlement or dead-letter queue. |
| **Data store:** Azure SQL | One transaction can cover order, load, inbox and outbox, even when an update moves an order between stores. | **Cosmos DB:** transactions stay within one partition, so a move between stores would need a saga. |
| **Compute:** Container Apps, scaled on queue depth | Runs this same host, API and consumer, and scales with holiday peaks. | **Functions:** a good fit for the consumer, but splits API, consumer and publisher into separate hosting models for little gain. |
| **Publishing decisions:** outbox to a Service Bus topic | OMS gets every committed decision, and other systems can subscribe later. | **Calling an OMS API directly:** an OMS outage would block intake or lose decisions. |

Moving to production:

- **Locking:** replace the database-wide lock with row locks: first the order, then a row for the
  target store and date. Only orders competing for the same slot then wait for each other.
- **Configuration:** hold capacity in SQL and read it inside the transaction, so a shut-off takes
  effect on the next decision.
- **Operations:** managed identity throughout; alerts on dead letters, queue age, unpublished outbox
  rows and rejection rate by reason.
