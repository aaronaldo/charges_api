using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace ChargesApi.Tests;

// Happy-path smoke tests for the charges service.
// These tests currently pass. That doesn't mean the service is correct.
public class ChargesApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly string _jwtToken;

    public ChargesApiTests(WebApplicationFactory<Program> factory) 
    {
        _factory = factory;
        // Generate a valid JWT token for testing
        _jwtToken = JwtTokenGenerator.GenerateToken(
            "your-secret-key-min-32-chars-long-for-production-use",
            "charges-api",
            "charges-api-client"
        );
    }

    [Fact]
    public async Task CreateChargeReturns201ForAFreshKey()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _jwtToken);

        var resp = await client.PostAsJsonAsync("/charges", new {
            idempotencyKey = "test_fresh_key",
            amount = 12.50m,
            currency = "USD",
            customerEmail = "happy@example.com",
            cardTokenReference = "tok_visa"
        });

        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("\"id\":\"ch_", body);
    }

    [Fact]
    public async Task MissingIdempotencyKeyReturns400()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _jwtToken);

        var resp = await client.PostAsJsonAsync("/charges", new {
            idempotencyKey = "",
            amount = 1.00m,
            currency = "USD",
            customerEmail = "x@y.com",
            cardTokenReference = "tok_visa"
        });

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task UnauthorizedRequestReturns401()
    {
        var client = _factory.CreateClient();
        // No JWT token provided

        var resp = await client.PostAsJsonAsync("/charges", new {
            idempotencyKey = "test_no_auth",
            amount = 1.00m,
            currency = "USD",
            customerEmail = "x@y.com",
            cardTokenReference = "tok_visa"
        });

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }
}
