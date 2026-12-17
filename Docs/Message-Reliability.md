# Message retry reliability

Retry identity is `(RoomId, SenderId, ClientMessageId)`. A retry returns the stored message ID, sequence, and timestamp with `Duplicate = true`; it never changes the original content or increments the room counter.

Concurrent requests first check for an existing row. If another request wins after that lookup, only a violation of `IX_Messages_RoomId_SenderId_ClientMessageId` triggers duplicate recovery. The losing transaction rolls back its counter increment, clears its failed tracked insert, and reads the committed winner. Other database failures remain failures.

Every successful send, including a duplicate retry, broadcasts the stored message. This heals a missed live push after a committed send. Recipients must apply messages by sequence and drop already-processed sequences; test clients exercise these rules. The production reconnect client is later Phase 5 work.

## Hub errors

Method failures return `HubException` with one of the following codes, defined in `HubErrorCodes`:

| Code | Meaning |
| --- | --- |
| `FORBIDDEN` | Caller is not permitted to access the room |
| `NOT_FOUND` | Room or message does not exist |
| `CONFLICT` | The operation conflicts with existing state |
| `VALIDATION_FAILED` | Invalid IDs, content, cursor, or other input |
| `INTERNAL_ERROR` | Unexpected server failure; details are logged only on the server |

Errors during authentication/connection establishment follow HTTP/SignalR authentication behavior. A live-broadcast failure after a committed save is logged and does not undo or suppress the saved message's ACK.

## Ordering and failure verification

- `ConcurrentOrderingTests` runs fifty parallel PostgreSQL sends twenty times per suite run. It verifies sequences `1..50`, unique ACK IDs, and the stored room counter.
- `LiveOrderEquivalenceTests` sends twenty messages per connected user concurrently. Both test conversations apply the planned sequence-buffering rules and must match each other and REST history exactly. This verifies the logical order; network arrival order itself is not guaranteed.
- `MessageFaultTests` discards an ACK and retries, injects a test-only exception immediately before transaction commit, and simulates a committed save that never reached broadcasting. It verifies one stored row per logical message and no counter gap after rollback.
- The concurrent-retry test uses a test-only SQL barrier so all fifty requests pass the initial missing-message lookup before any counter update executes. This forces the unique-violation recovery path.

Fault injectors and reference client ordering logic exist only in the test project. The production client and its persistent gap-recovery behavior remain later Phase 5 work.

## Reconnect catch-up (P5.1)

`Reconnect(roomId, lastSequence)` checks room membership, subscribes the socket using the same room gate as member eviction, and then queries missed messages through `ISyncService`. The query returns an ascending page of positions strictly greater than `lastSequence`. `HasMore` checks for remaining messages beyond the last returned position. Page size comes from `Chat:PageSize` and is capped at `Chat:MaxPageSize`.

Call again with the last sequence in each returned page until `HasMore` is false. Negative cursors are rejected; a cursor at or beyond the newest message returns an empty page with `HasMore = false`. Repeated subscriptions are idempotent and removed members cannot rejoin.

Live messages can overlap catch-up results. The client must merge by sequence, buffer future positions, and ignore already-applied positions. `ReconnectTests` gates the actual query, sends a message while it is paused, proves that the socket already receives live messages, then verifies the complete ordered result using the test reference sequence rules. Other tests cover cursor paging, empty backlogs, repeated joins, invalid cursors, and non-member rejection.

The initial sync-service implementation is included as the dependency needed by P5.1. No production client, automatic reconnect loop, or persistent client state is introduced here.

## Feature branches and issue commits

Branches group related work from the planning document. Each listed issue has its own implementation commit; each feature branch is merged into `develop` with a merge commit.

| Feature branch | Separate issue commits |
| --- | --- |
| `feature/message-retry-reliability` | [P4.1 / #14](https://github.com/Asser-ElSayed/Chat-Server/issues/14), [P4.2 / #15](https://github.com/Asser-ElSayed/Chat-Server/issues/15), [P4.3 / #16](https://github.com/Asser-ElSayed/Chat-Server/issues/16) |
| `feature/ordering-and-fault-verification` | [P4.4 / #17](https://github.com/Asser-ElSayed/Chat-Server/issues/17), [P4.5 / #18](https://github.com/Asser-ElSayed/Chat-Server/issues/18), [P4.6 / #19](https://github.com/Asser-ElSayed/Chat-Server/issues/19) |
| `feature/reconnect-catch-up` | [P5.1 / #20](https://github.com/Asser-ElSayed/Chat-Server/issues/20) |

Run the complete suite with Docker available:

```sh
dotnet test ReliableChat.sln --configuration Release
```

The existing GitHub Actions workflow runs these tests on feature-branch and `develop` pushes. No test database secrets are needed.

Validated on December 16, 2026: the Release build succeeded and **88 tests passed** (16 unit, 72 PostgreSQL integration), with none skipped. The CI-equivalent coverage run included all twenty 50-sender ordering iterations. The pre-existing `Microsoft.Bcl.Cryptography 10.0.2` high-severity dependency advisory is still reported by NuGet.
