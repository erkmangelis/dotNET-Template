# gRPC

The notes are also a gRPC service, next to the REST API, for other services that want a typed
contract, HTTP/2 and streaming. Both styles call the same `NoteService`, so validation, ownership,
plan limits, cache removal, events and messages are the same whichever one changed a note.

The contract is `src/MyProject.Api/Features/Grpc/notes.proto` (package `notes.v1`):

| Method | What it does | Fails with |
| --- | --- | --- |
<!--#if (UseBilling) -->
| `CreateNote` | Creates a note | `INVALID_ARGUMENT`, `ALREADY_EXISTS` (title taken), `RESOURCE_EXHAUSTED` (plan limit) |
<!--#else -->
| `CreateNote` | Creates a note | `INVALID_ARGUMENT`, `ALREADY_EXISTS` (title taken) |
<!--#endif -->
| `GetNote` | One note by id | `NOT_FOUND` |
| `UpdateNote` | Replaces title and content; send `version` to refuse a stale write | `NOT_FOUND`, `ABORTED` (changed since `version`), `ALREADY_EXISTS` |
| `DeleteNote` | Deletes a note, optionally only at `version` | `NOT_FOUND`, `ABORTED` |
| `ListNotes` | A page of notes with the total count, filtered and sorted as `GET /v1/notes` is | `INVALID_ARGUMENT` |
| `ExportNotes` | Streams every matching note, one message each | `UNIMPLEMENTED` when the `NoteExport` flag is off |

<!--#if (UseAuth) -->
Calls carry the same bearer token as REST calls, in the `authorization` metadata, and each user
sees only their own notes (`NOT_FOUND` for anyone else's).
<!--#if (UseTenancy) -->
The organization goes in the `x-organization-id` metadata, as the header does for REST.
<!--#endif -->
<!--#endif -->

## The port

gRPC needs HTTP/2. Without TLS, HTTP/2 has to be spoken from the first byte ("h2c", prior
knowledge), and a port can't offer both that and HTTP/1.1. So gRPC has a port of its own, `8081`
(`Grpc:Port`), with HTTP/2 only, while 8080 stays HTTP/1.1 and HTTP/2 for REST and health checks.
In production TLS ends at the proxy or ingress, which forwards gRPC to 8081.

<!--#if (UseOidc) -->
`docker compose up` publishes it on the host as `localhost:8082` (`GRPC_PORT`), because the dev
Keycloak already uses 8081. `dotnet run` listens on `localhost:5081`.
<!--#else -->
`docker compose up` publishes it on the host as `localhost:8081` (`GRPC_PORT`); `dotnet run`
listens on `localhost:5081`.
<!--#endif -->

## Try it

In Development the server answers gRPC reflection, so [grpcurl](https://github.com/fullstorydev/grpcurl)
needs no `.proto` file:

```bash
grpcurl -plaintext localhost:5081 list
grpcurl -plaintext -d '{"title":"From gRPC"}' localhost:5081 notes.v1.Notes/CreateNote
grpcurl -plaintext -d '{"page_size":5}' localhost:5081 notes.v1.Notes/ListNotes
grpcurl -plaintext localhost:5081 grpc.health.v1.Health/Check
```

Reflection is off outside Development: clients use the `.proto` file, not discovery.

## Health

`grpc.health.v1.Health/Check` with an empty service name answers `SERVING` when the readiness checks
pass, the same checks as `/health/ready`, so a load balancer or an orchestrator's `grpc` health probe can use it.

## Clients

Copy `notes.proto` into the client project and let `Grpc.Tools` generate the client
(`<Protobuf Include="notes.proto" GrpcServices="Client" />`). The integration tests in
`tests/MyProject.Api.IntegrationTests/Grpc` do exactly that against the test server.

## Changing the contract

The `.proto` file is a public contract: field numbers are what goes over the wire.

- Add fields with new numbers; never reuse or renumber one. Mark a removed field `reserved`.
- A field that can be absent is `optional` (or a wrapper), so "not sent" differs from "empty".
- A change a client can't handle gets a new package (`notes.v2`) next to the old one.
- Add a method to `NotesGrpcService` and let it call `NoteService`, so the rules stay in one place.

## Limits

Messages are limited to 1 MB (`MaxReceiveMessageSize`). Rate limits apply to the gRPC port too,
except the health service. Detailed error messages are only sent in Development.
