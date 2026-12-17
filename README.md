# Reliable Socket Chat Server

A planned real-time chat backend for private rooms, built around a simple idea: **messages should stay safe, stay in order, and remain recoverable after a disconnect.**

> **Project status: Phases 1-4 and P5.1 implemented.** Authentication, private rooms, live messaging, transactional ordering, safe retries, and server-side reconnect catch-up are available. The production recovery client remains later Phase 5 work.


## Overview

- **Private conversations:** only room members can join, send messages, or read history.
- **Live delivery:** SignalR pushes new messages to connected members without polling.
- **Durable messages:** PostgreSQL saves a message before the server confirms it.
- **Safe retries:** sending the same logical message again does not create another stored message.
- **Consistent order:** every message receives a sequence number within its room.
- **Reconnect recovery:** returning clients fetch missed messages and combine them with live updates.
- **Backend first:** a console demo will demonstrate the system; a frontend is outside the MVP scope.

The design comes from the [planning document](Docs/Planning%20Document.pdf), especially its architecture and project structure sections.

## How the system will work

### 1. Sign in and join a private room

- A user registers or logs in through the REST API and receives a JWT access token.
- The user sends that token when calling protected endpoints or connecting to SignalR.
- A room creator becomes its owner and first member, and can add other members.
- The server checks membership before allowing room subscriptions, sending, history access, or reconnect recovery.
- Removing a member also removes their live connections from the room's SignalR group.

### 2. Send, save, and confirm a message

1. The client creates a **client message ID** for a new message.
2. The server checks authentication, membership, and message validity.
3. If the same room, sender, and client message ID already exist, the server returns the original message result.
4. Otherwise, one database transaction increments the room's sequence counter and saves the message.
5. After the transaction commits, the server can return an **ACK** (acknowledgment) and broadcast the stored message to the room.

**An ACK means the message was saved.** It does not mean every recipient has received or read it. Live broadcasts are best effort; stored history supports recovery.

### 3. Retry safely when a connection fails

- If a client loses an ACK, it retries using the **same client message ID**.
- A database uniqueness rule prevents a second stored copy, including simultaneous retries.
- The server returns the original message ID and sequence number, marked as a duplicate retry.
- The stored message can be broadcast again to recover a missed push; clients ignore sequence numbers they already processed.

### 4. Keep everyone in the same order

- Each room has its own sequence: **1, 2, 3, ...**
- Updating the room counter and saving its message happen in the same transaction.
- Concurrent senders wait on that room's counter, giving stored messages one agreed order.
- Live pushes can arrive out of order. Clients buffer them and display messages strictly by sequence.
- History uses the same sequence order, so live conversations and saved history agree.

### 5. Catch up after reconnecting

1. The client remembers its last processed sequence number for each room.
2. The server checks membership and subscribes the connection to live updates **before** querying missed messages.
3. The client fetches history in pages after its last processed sequence.
4. While catching up, it buffers live messages and combines both sources in sequence order.
5. It drops duplicates and requests another catch-up if a gap remains.

**Example:** Bob disconnects. Alice sends M1 and M2. Bob reconnects while Alice sends M3. Bob should end up with **M1, M2, M3**, once each and in order.

## Planned architecture

```mermaid
flowchart TD
    Client[Console clients / scripted demo]
    API[REST API: sign-in, rooms, members, history]
    Hub[SignalR hub: live messages and reconnect]
    Services[Application services: access checks, save, retry, order, sync]
    Data[Entity Framework Core + Npgsql]
    DB[(PostgreSQL)]

    Client -->|HTTPS + JWT| API
    Client <-->|WebSocket + JWT| Hub
    API --> Services
    Hub --> Services
    Services --> Data
    Data --> DB
```

- **Controllers and hub:** accept requests and delegate work to services.
- **Application services:** enforce room access and coordinate messaging rules.
- **PostgreSQL:** the source of truth for users, rooms, membership, messages, and ordering.
- **Client:** handles retries, sequence tracking, buffering, and recovery.
- **Optional Redis backplane:** forwards live events between server instances for the stretch goal. Durable state remains in PostgreSQL.

## Planned technology stack

| Technology | Purpose |
| --- | --- |
| C# / .NET 10 | Language and application platform (the plan allows .NET 8 or later) |
| ASP.NET Core Web API | Authentication, rooms, membership, and history endpoints |
| SignalR | Live messaging and reconnect calls |
| PostgreSQL | Durable storage, transactions, and uniqueness rules |
| Entity Framework Core + Npgsql | Database access, mappings, and migrations |
| JWT Bearer + PasswordHasher | Access tokens and password hashing |
| xUnit + Testcontainers | Unit tests and integration tests against real PostgreSQL |
| Docker Compose | Local PostgreSQL; optional Redis later |
| Redis (stretch goal) | Live event delivery across multiple server instances |

## Repository structure

```text
Reliable Chat Server/
|-- README.md
|-- .gitignore
|-- ReliableChat.sln
|-- global.json
|-- docker-compose.yml
|-- .env.example
|-- .config/dotnet-tools.json
|-- Docs/
|   |-- Planning Document.pdf
|   `-- Phase-1.md
|-- src/
|   `-- ReliableChatServer/
|       |-- Controllers/
|       |-- Hubs/
|       |-- Models/
|       |-- DTOs/
|       |   |-- Auth/
|       |   |-- Rooms/
|       |   `-- Messages/
|       |-- Data/
|       |   `-- Configurations/
|       |-- Services/
|       |   |-- Interfaces/
|       |   `-- Implementations/
|       |-- Middleware/
|       |-- Validators/
|       |-- Constants/
|       |-- Exceptions/
|       |-- Health/
|       |-- Options/
|       |-- Migrations/
|       |-- Program.cs
|       |-- appsettings.json
|       `-- ReliableChatServer.csproj
|-- tests/
|   |-- ReliableChatServer.UnitTests/
|   `-- ReliableChatServer.IntegrationTests/
`-- tools/
    `-- ReliableChatServer.DemoClient/
```

Folders reserved for later phases contain a `.gitkeep` placeholder so they appear when the repository is cloned.

| Folder | Intended contents |
| --- | --- |
| `Docs/` | Planning and project documentation |
| `Controllers/` | REST endpoints for authentication, rooms, members, and history |
| `Hubs/` | SignalR chat hub and client event contracts |
| `Models/` | User, Room, RoomMember, and Message entities |
| `DTOs/` | Request and response shapes, grouped by feature |
| `Data/` and `Data/Configurations/` | Database context, entity mappings, indexes, and constraints |
| `Services/Interfaces/` | Contracts for authentication, tokens, rooms, room access, messaging, and synchronization |
| `Services/Implementations/` | Implementations of those service contracts |
| `Middleware/` | Shared HTTP error handling |
| `Exceptions/` | Not-found, forbidden, conflict, and validation errors |
| `Health/` | PostgreSQL connectivity and migration readiness check |
| `Validators/` | Request validation rules |
| `Constants/` | Shared names such as SignalR events |
| `Options/` | Typed JWT and chat settings |
| `Migrations/` | Initial EF Core migration and model snapshot; add later schema changes here |
| `tests/ReliableChatServer.UnitTests/` | Focused tests for service and validation behavior |
| `tests/ReliableChatServer.IntegrationTests/` | Database, API, live messaging, concurrency, and recovery tests |
| `tools/ReliableChatServer.DemoClient/` | Console clients and the scripted Alice/Bob demo |

## Planned delivery stages

- [x] **1. Foundation:** create .NET projects, database mappings, constraints, and local database setup.
- [x] **2. Identity and rooms:** registration, login, JWT validation, room ownership, and membership checks.
- [x] **3. Live messaging:** room subscriptions, transactional saves, ACKs, broadcasts, and history.
- [x] **4. Reliability:** safe retries, concurrent-send ordering, and failure scenarios.
- [ ] **5. Recovery:** paged catch-up, client buffering, duplicate filtering, and gap recovery.
- [ ] **6. Demo and delivery:** scripted acceptance scenario, final verification, and optional multi-instance Redis support.

## Running the project

Prerequisites: **.NET 10 SDK** (see `global.json`), **Docker Desktop with Linux containers**, and Docker Compose. Run commands from the repository root.

1. Copy `.env.example` to `.env` and replace `POSTGRES_PASSWORD` with a local password. `.env` is ignored by Git.
2. Start PostgreSQL:

   ```sh
   docker compose up -d --wait
   ```

3. Store the API connection string in development user-secrets, using the **same database, username, password, and host port as `.env`**:

   ```sh
   dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Port=5432;Database=reliablechat;Username=reliablechat;Password=<your-local-password>" --project src/ReliableChatServer
   dotnet user-secrets set "Jwt:SigningKey" "<your-random-signing-key-at-least-32-bytes>" --project src/ReliableChatServer
   ```

4. Restore and run:

   ```sh
   dotnet tool restore
   dotnet restore ReliableChat.sln
   dotnet build ReliableChat.sln --no-restore
   dotnet run --project src/ReliableChatServer --launch-profile http
   ```

5. Open [http://localhost:5241/health](http://localhost:5241/health). Expect **HTTP 200** and `Healthy`. Development startup applies the initial migration automatically. An unavailable database or pending migrations makes health return **503**.

**Compose currently runs PostgreSQL only.** The API runs on the host, so its connection string uses `localhost`, not the Compose service name. Redis belongs to the later stretch goal.

`.env` configures Compose; the API reads user-secrets or the environment variable `ConnectionStrings__DefaultConnection`. It does not automatically load `.env`. No credentials are committed in appsettings.

### Verify Phase 1

With Docker running:

```sh
dotnet test ReliableChat.sln
dotnet ef migrations has-pending-model-changes --project src/ReliableChatServer
docker compose config --quiet
docker compose ps
```

Integration tests start their own disposable PostgreSQL container using Testcontainers and apply the checked-in migration through application startup. They do not use or reset your Compose database. Tests fail if Docker is unavailable; they are not silently skipped.

For unit tests alone:

```sh
dotnet test tests/ReliableChatServer.UnitTests
```

Outside Development, migrations must be applied explicitly before serving traffic:

```sh
dotnet ef database update --project src/ReliableChatServer
```

Provide the connection string through your deployment's environment or secret store. See [Microsoft's migration guidance](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying) for deployment options.

Stop the local database with `docker compose down`. Its named volume retains data. Changing the password in `.env` after the volume is initialized does not change the existing database password; keep credentials aligned or update the database role deliberately.

## Messaging and reconnect API

- **Connect:** `/hubs/chat`, authenticated with a JWT bearer token or hub-scoped `access_token` query parameter. REST accepts bearer headers only.
- **JoinRoom(roomId):** checks membership, subscribes the socket, and returns the latest room sequence number.
- **LeaveRoom(roomId):** unsubscribes this socket. Removing a member over REST evicts all of their subscribed sockets immediately.
- **SendMessage({ roomId, clientMessageId, content }):** saves the message and room sequence in one transaction, broadcasts `ReceiveMessage` to subscribed members including the sender, and returns `{ messageId, sequenceNumber, createdAt, duplicate }` after commit.
- **History:** `GET /api/rooms/{roomId}/messages?afterSequence=0&limit=50`, members only. The cursor is exclusive and results are ordered by sequence.
- **Reconnect(roomId, lastSequence):** checks membership, subscribes the connection before querying, and returns `{ messages, hasMore }` after the exclusive sequence cursor. Repeat with the last returned sequence until `hasMore` is false. Buffer concurrent live pushes and discard already-applied sequence numbers.
- **Limits:** `Chat:MaxMessageLength` defaults to 4000, `Chat:PageSize` to 50, and `Chat:MaxPageSize` to 200. Requested page sizes above the maximum are capped; non-positive limits and negative cursors are rejected.
- **Errors:** hub failures use `FORBIDDEN`, `NOT_FOUND`, `CONFLICT`, `VALIDATION_FAILED`, or `INTERNAL_ERROR`; REST uses HTTP status codes and ProblemDetails.

Retry the same logical message using the same `clientMessageId`. The server returns the original ID, sequence, and timestamp with `duplicate = true`, saves no extra row, and re-broadcasts the stored content. Concurrent retries are resolved by the database retry-identity index. A live broadcast is best effort and its failure does not undo a committed message.

Concurrent socket pushes can arrive out of order or more than once. Clients must buffer by sequence and drop already-applied positions, including overlaps between live delivery and catch-up pages. The test reference client verifies these rules; the production client recovery engine remains later Phase 5 work. See [message reliability, reconnect, and verification](Docs/Message-Reliability.md).

The [Phase 2-3 handoff](Docs/Phase-2-3.md) maps the seven GitHub issues to their implementation and tests.

## Automated testing with GitHub Actions

The [CI workflow](.github/workflows/ci.yml) runs on **every push to any branch or tag** and on pull requests when opened, reopened, or updated. It can also be started manually from the repository's **Actions** tab.

- **Build:** installs the SDK from `global.json`, restores dependencies, and builds the full solution in Release mode.
- **Configuration check:** verifies Docker availability and validates Compose using `.env.example`.
- **Tests:** runs all unit and integration tests. Testcontainers provides a disposable PostgreSQL database; no GitHub secrets or local user-secrets are required.
- **Reports:** saves TRX test results and Cobertura coverage files in a `test-results` artifact for 14 days, including reports produced before a test failure.
- **Failure handling:** a build or test failure marks the workflow as failed. The job has a 20-minute timeout.

Commit and push the workflow to activate push checks. To require passing tests before merging, configure a GitHub branch ruleset to require the **Build and test** status check after its first run.

To run the same build and tests locally with Docker running:

```sh
dotnet restore ReliableChat.sln
dotnet build ReliableChat.sln --configuration Release --no-restore
dotnet test ReliableChat.sln --configuration Release --no-build --no-restore --logger trx --collect "XPlat Code Coverage" --results-directory TestResults
```

## MVP boundaries

- **Included in the plan:** private rooms, authentication, persistent live messages, safe retries, ordering, recovery, and a console demo.
- **Stretch goal:** multiple server instances sharing PostgreSQL and a Redis backplane.
- **Outside the MVP:** frontend UI, attachments, typing indicators, read receipts, and message editing or deletion.
