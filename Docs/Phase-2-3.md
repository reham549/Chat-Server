# P2.6 through P3.6 handoff

Seven issues are implemented in seven separate commits, in dependency order.

| Issue | Implementation | Evidence |
| --- | --- | --- |
| [P2.6 / #7](https://github.com/Asser-ElSayed/Chat-Server/issues/7) | REST identity and room endpoints; repaired missing membership DTO, broken tests, and duplicate package references | `IdentityAndRoomTests`: registration/login, 400/401/403/409, private rooms, membership management, and password hash protection |
| [P3.1 / #8](https://github.com/Asser-ElSayed/Chat-Server/issues/8) | Typed SignalR hub, constants, and message DTOs | `HubAuthenticationTests`: actual WebSockets with query tokens; missing/invalid tokens and REST query tokens rejected |
| [P3.2 / #9](https://github.com/Asser-ElSayed/Chat-Server/issues/9) | Membership-gated join, leave, connection tracking, eviction, and disconnect cleanup | `RoomSubscriptionTests`, `ConnectionTrackerTests`, and the actual socket disconnect test |
| [P3.3 / #10](https://github.com/Asser-ElSayed/Chat-Server/issues/10) | Atomic room counter update and message insert in one PostgreSQL transaction | `MessageStorageTests`: per-room sequences, committed ACKs, unauthorized sends, and rollback without gaps |
| [P3.4 / #11](https://github.com/Asser-ElSayed/Chat-Server/issues/11) | Validation, post-commit broadcast, stable hub domain errors, and durable ACKs | `LiveSendTests`: sender and peer delivery; invalid sends save nothing |
| [P3.5 / #12](https://github.com/Asser-ElSayed/Chat-Server/issues/12) | Member-only history, exclusive sequence cursor, ascending order, and configurable cap | `MessageHistoryTests`: cursor pages, invalid input, 401/403, default size, and maximum cap |
| [P3.6 / #13](https://github.com/Asser-ElSayed/Chat-Server/issues/13) | Phase 3 acceptance using actual SignalR clients and PostgreSQL | `PhaseThreeAcceptanceTests`: Alice/Bob chat, Carol rejected on join/send/history, ACKed rows visible from fresh database connections |

Live-delivery assertions await events with bounded timeouts. Eviction tests use an ordered direct-message barrier on the same socket rather than sleeping to infer absence of a group message. A test tracker decorator signals the actual server disconnect callback for deterministic lifecycle verification.

## Implementation details

- `UPDATE ... RETURNING` is materialized with `ToListAsync` before taking its single result. Applying `SingleAsync` directly would ask EF to compose a query over a PostgreSQL UPDATE statement.
- Membership removal and group joins share a gate per room, with membership rechecked inside the gate. A join racing removal cannot subscribe after removal completes.
- All application data remains in PostgreSQL. The tracker stores only local socket subscriptions; multi-instance eviction and Redis are later work.
- History filters on room and sequence, orders by sequence, and takes a capped page. The existing unique `(RoomId, SequenceNumber)` index supports this range query. PostgreSQL can choose a sequential scan for small tables.
- `Chat` options reject content limits exceeding the schema limit and invalid page-size combinations at startup.
- Test JWT settings are supplied by the factory; the suite requires Docker but no local or GitHub secrets.

## Run

```sh
dotnet test ReliableChat.sln --configuration Release
```

The existing CI workflow runs the full suite on pushes and PRs. Local setup, JWT signing-key configuration, and the hub contract are documented in the README.

Validation completed: **50 tests passed** (16 unit tests and 34 PostgreSQL integration tests), with none skipped. The Release build passed. Restore/build still reports the pre-existing high-severity advisory for transitive `Microsoft.Bcl.Cryptography` version `10.0.2`.

Safe retries, concurrent retry handling, reconnect methods, and client reorder buffers remain in Phases 4-5, as specified by the issues.
