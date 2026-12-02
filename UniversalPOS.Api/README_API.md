# NexusPOS API

Configure (User Secrets or environment variables, never commit):

```
# the connection string is shared with the desktop project (same User Secrets id): if the desktop already works, it is already set.
# otherwise:
dotnet user-secrets set "ConnectionStrings:NexusPOS" "<sql server connection string>" --project UniversalPOS.Desktop
dotnet user-secrets set "Jwt:Key" "<at least 32 random characters>" --project UniversalPOS.Api
```

Flow: `POST /api/auth/login` -> token -> `Authorization: Bearer <token>`.
A sale needs an open shift: `POST /api/shifts/open` {terminalId, openingFloat}, then `POST /api/sales`, `/items`, `/payments` (or `/split-payment`), `/complete`.
The shift and terminal are looked up from the database for the signed-in user on every request; they are never read from the client.

Returns: `GET /api/returns/lookup/{saleId}`, then `POST /api/returns` with a client-made `operationId` (repeat the same id when retrying).

Errors: 401 not signed in, 403 missing permission, 400 `{code,message}` rule violated, 409 concurrent change, 429 too many sign-in attempts.
