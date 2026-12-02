using LuaTools.Infrastructure.Network;
using Xunit;

namespace LuaTools.Tests;

// SEC-001: tolerant parsing of /api/manifest/check — the endpoint's envelope isn't
// contractual, so every plausible shape must collapse to the name→status map the
// selector consumes, with keys filtered to known sources and statuses normalized.
public class ManifestCheckParseTests
{
    [Fact]
    public void Flat_dictionary_parses()
    {
        var r = LuaToolsApiClient.ParseSourceStatuses("""{"Ryuu":"available","Sushi":"unavailable"}""");
        Assert.NotNull(r);
        Assert.Equal("available", r!["Ryuu"]);
        Assert.Equal("unavailable", r["Sushi"]);
    }

    [Fact]
    public void Nested_sources_object_parses()
    {
        var r = LuaToolsApiClient.ParseSourceStatuses("""{"sources":{"Ryuu":"available","Skyflare":"unavailable"}}""");
        Assert.NotNull(r);
        Assert.Equal("available", r!["Ryuu"]);
        Assert.Equal("unavailable", r["Skyflare"]);
    }

    [Fact]
    public void Array_of_name_status_entries_parses()
    {
        var r = LuaToolsApiClient.ParseSourceStatuses(
            """{"sources":[{"name":"Ryuu","status":"available"},{"name":"Sushi","available":false}]}""");
        Assert.NotNull(r);
        Assert.Equal("available", r!["Ryuu"]);
        Assert.Equal("unavailable", r["Sushi"]);
    }

    [Fact]
    public void Boolean_values_parse()
    {
        var r = LuaToolsApiClient.ParseSourceStatuses("""{"Ryuu":true,"Sushi":false}""");
        Assert.NotNull(r);
        Assert.Equal("available", r!["Ryuu"]);
        Assert.Equal("unavailable", r["Sushi"]);
    }

    [Fact]
    public void Object_values_unwrap_status_or_available()
    {
        var r = LuaToolsApiClient.ParseSourceStatuses(
            """{"Ryuu":{"status":"available","url":"https://x"},"Sushi":{"available":false}}""");
        Assert.NotNull(r);
        Assert.Equal("available", r!["Ryuu"]);
        Assert.Equal("unavailable", r["Sushi"]);
    }

    [Fact]
    public void Metadata_keys_are_filtered_out()
    {
        var r = LuaToolsApiClient.ParseSourceStatuses(
            """{"checked_at":"2026-01-01","count":2,"sources":{"Ryuu":"available"}}""");
        Assert.NotNull(r);
        Assert.Single(r!);
        Assert.Equal("available", r["Ryuu"]);
    }

    [Fact]
    public void Keys_are_canonicalized_to_source_meta_casing()
    {
        var r = LuaToolsApiClient.ParseSourceStatuses("""{"ryuu":"available","twentytwo cloud":"unavailable"}""");
        Assert.NotNull(r);
        Assert.Equal("available", r!["Ryuu"]);
        Assert.Equal("unavailable", r["TwentyTwo Cloud"]);
    }

    [Fact]
    public void Unknown_sources_are_dropped()
    {
        var r = LuaToolsApiClient.ParseSourceStatuses("""{"NotARealSource":"available","Ryuu":"unavailable"}""");
        Assert.NotNull(r);
        Assert.Single(r!);
        Assert.Equal("unavailable", r["Ryuu"]);
    }

    [Theory]
    [InlineData("ok", "available")]
    [InlineData("found", "available")]
    [InlineData("yes", "available")]
    [InlineData("missing", "unavailable")]
    [InlineData("not_found", "unavailable")]
    [InlineData("none", "unavailable")]
    public void Status_vocabulary_is_normalized(string raw, string expected)
    {
        var r = LuaToolsApiClient.ParseSourceStatuses($$"""{"Ryuu":"{{raw}}"}""");
        Assert.Equal(expected, r!["Ryuu"]);
    }

    [Fact]
    public void Unknown_vocabulary_passes_through()
    {
        var r = LuaToolsApiClient.ParseSourceStatuses("""{"Ryuu":"maintenance"}""");
        Assert.Equal("maintenance", r!["Ryuu"]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"unknown\":\"available\"}")]
    public void Unusable_payloads_return_null(string json)
    {
        Assert.Null(LuaToolsApiClient.ParseSourceStatuses(json));
    }
}
