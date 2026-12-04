# MidwayProxy.Client

The NuGet package `MidwayProxy.Client`; its namespace is `Midway.Client`.

Client, models and expression language for [Midway](https://fgilde.github.io/Midway/), the developer
debugging proxy. Use it to read recorded traffic, wait for and assert on requests in integration
tests, and add mocks, delays, failures and breakpoints from code.

```csharp
using var midway = new MidwayClient(new Uri("http://localhost:4180"));

await using var _ = await midway.FailAsync("GET /prices/**", 503);   // gone when disposed

await app.PlaceOrderAsync();

var order = await midway.WaitForExchangeAsync("POST /orders status:2xx");
Assert.Equal("EUR", order.Request.Body.Text is { } body ? JsonDocument.Parse(body).RootElement.GetProperty("currency").GetString() : null);
await midway.AssertNoFailuresAsync("listener:api");
```

See the [documentation](https://fgilde.github.io/Midway/) for the expression language and every API.
