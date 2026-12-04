<img src="https://raw.githubusercontent.com/fgilde/Midway/main/assets/icon.png" alt="" width="96" align="right">

# Midway

**The developer debugging proxy.** Like Fiddler, but simpler — built to sit between the services of a .NET Aspire app, run on its own in Docker, or drive your integration tests.

[![QuickRun](https://quickrun.org/badge.svg)](https://quickrun.org/run?repo=fgilde/Midway)

![Midway: live traffic and an exchange in detail](https://raw.githubusercontent.com/fgilde/Midway/main/docs/assets/screenshot.png)

Midway records every request and response that passes through it and shows them live in a browser UI. Rules **pause**, **edit**, **mock**, **redirect**, **delay** and **fail** traffic. One small expression language — `POST /orders/** status>=400 duration>1s` — is used for filters, rule conditions and test assertions.

- **Listeners**: reverse proxy in front of a service, forward HTTP(S) proxy (HTTPS decrypted with Midway's own CA), or capture listener for webhooks
- **Rules**: mock, redirect, set/remove headers and query parameters, rewrite bodies and JSON, change status, delay, abort, hang, tag
- **Breakpoints**: hold a request or response, edit it, send it on, answer it yourself or drop it
- WebSockets, multipart, gzip/deflate/br, replay and compose, HAR import/export, trace ids, retries grouped
- Optional sign-in: passwords, users with roles, OpenID Connect, API keys

**Documentation: <https://fgilde.github.io/Midway/>** ([Deutsch](https://fgilde.github.io/Midway/de/))

## Quick start

### Docker

```bash
docker run --rm -p 8080:8080 -p 9001:9001 -v midway-data:/data \
  ghcr.io/fgilde/midway --listen 9001=http://host.docker.internal:5123
```

Open <http://localhost:8080> and call `http://localhost:9001` instead of `:5123`. [More](https://fgilde.github.io/Midway/docker.html)

### dotnet tool

```bash
dotnet tool install -g Midway
midway --listen 9001=http://localhost:5123      # UI on http://localhost:4180
```

### .NET Aspire

```bash
dotnet add package Nextended.Aspire.Hosting.Midway
```

```csharp
var api = builder.AddProject<Projects.Api>("api");
builder.AddProject<Projects.Web>("web")
       .WithProxiedReference(api);   // web -> Midway -> api, service discovery rewritten
```

[More](https://fgilde.github.io/Midway/aspire.html)

### Tests

```bash
dotnet add package MidwayProxy.Client
```

```csharp
using var midway = new MidwayClient(new Uri("http://localhost:4180"));

await using (await midway.FailAsync("GET /prices/**", 503))   // removed when disposed
{
    await PlaceOrderAsync();
}

await midway.WaitForExchangeAsync("POST /orders status:2xx");
await midway.AssertNoFailuresAsync("listener:api");
```

[More](https://fgilde.github.io/Midway/testing.html)

## Command line

```text
midway [--ui <port>] [--listen <port>=<url>]... [--forward <port>] [--capture <port>] [--data <dir>]
midway hash-password <password>
```

All environment variables: [Configuration](https://fgilde.github.io/Midway/configuration.html) · Sign-in: [Sign-in](https://fgilde.github.io/Midway/authentication.html)

## Building from source

```bash
dotnet build -c Release   # .NET 10 SDK; Release also builds the UI in web/ (Node.js)
dotnet test
docker build -t midway .
```

## License

MIT — see [LICENSE](LICENSE).
