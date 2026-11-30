using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Geocoding;
using RackPulse.Contracts.Navigation;
using RackPulse.Contracts.Security;
using RackPulse.Core.Navigation;
using RackPulse.Core.Traceability;
using RackPulse.Data.Geocoding;
using RackPulse.Mock;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>
/// Cierre P2-1 · ORC-216 (enlaces <c>rackpulse://</c>, notas y borrado de locales) y ORC-217 (geocodificación con
/// Nominatim). Cero tráfico de red real: <see cref="NominatimGeocodingService"/> se prueba con un
/// <see cref="HttpMessageHandler"/> simulado y un <see cref="TimeProvider"/> sintético.
/// </summary>
public sealed class P2SiteUriAndGeocodingTests
{
    private static readonly Guid SampleId = Guid.Parse("6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11");

    // =====================================================================================================
    // ORC-216 · RackPulseUriParser
    // =====================================================================================================

    [Theory]
    [InlineData(DeepLinkTarget.Site, "site")]
    [InlineData(DeepLinkTarget.Floor, "floor")]
    [InlineData(DeepLinkTarget.Room, "room")]
    [InlineData(DeepLinkTarget.Rack, "rack")]
    [InlineData(DeepLinkTarget.Device, "device")]
    [InlineData(DeepLinkTarget.Port, "port")]
    public void UriParser_BuildIsCanonicalLowercase_AndRoundTripsEveryTarget(DeepLinkTarget target, string host)
    {
        var expected = $"rackpulse://{host}/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11";

        Assert.Equal(expected, RackPulseUriParser.Build(target, SampleId));
        Assert.Equal(expected, RackPulseUriParser.Build(new RackPulseDeepLink(target, SampleId)));
        var uri = RackPulseUriParser.BuildUri(target, SampleId);
        Assert.True(uri.IsAbsoluteUri);
        Assert.Equal(RackPulseDeepLink.Scheme, uri.Scheme);
        Assert.Equal(host, uri.Host);

        Assert.True(RackPulseUriParser.TryParse(uri, out var fromUri));
        Assert.Equal(new RackPulseDeepLink(target, SampleId), fromUri);
        Assert.True(RackPulseUriParser.TryParse(expected.ToUpperInvariant(), out var upper));
        Assert.Equal(new RackPulseDeepLink(target, SampleId), upper);
        Assert.True(RackPulseUriParser.TryParse("\t " + expected + "/ \r\n", out var padded));
        Assert.Equal(new RackPulseDeepLink(target, SampleId), padded);
    }

    [Theory]
    [InlineData("rackpulse://Rack/6F1C3C2E-8D0B-4C1E-9A52-0E9F7F1D2A11", true)]
    [InlineData("rackpulse://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11/", true)]
    [InlineData("rackpulse://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11//", false)]
    [InlineData("rackpulse://rack//6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11", false)]
    [InlineData("rackpulse:///6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11", false)]
    [InlineData("rackpulse://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11?", false)]
    [InlineData("rackpulse://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11?select=port", false)]
    [InlineData("rackpulse://rack?id=6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11", false)]
    [InlineData("rackpulse://rack\\6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11", false)]
    [InlineData("rackpulse://rack/(6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11)", false)]
    [InlineData("rackpulse://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a1", false)]
    [InlineData("rackpulse://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11\u0000", false)]
    [InlineData("rackpulse://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11\n/x", false)]
    [InlineData("rackpulse://port", false)]
    [InlineData("rackpulse://", false)]
    [InlineData("rackpulse", false)]
    [InlineData("   ", false)]
    [InlineData("file:///C:/rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11", false)]
    [InlineData("rackpulsex://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11", false)]
    public void UriParser_SlashAndQueryContract_NeverThrows(string value, bool valid)
    {
        var parsed = RackPulseUriParser.TryParse(value, out var link);
        Assert.Equal(valid, parsed);
        if (valid) Assert.Equal(new RackPulseDeepLink(DeepLinkTarget.Rack, SampleId), link);
        else Assert.Null(link);
    }

    [Fact]
    public void UriParser_NullUri_LongAndRandomInputs_NeverThrow()
    {
        Assert.False(RackPulseUriParser.TryParse((Uri?)null, out var none));
        Assert.Null(none);

        var exactly = "rackpulse://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11";
        Assert.True(RackPulseUriParser.TryParse(exactly.PadLeft(RackPulseUriParser.MaxLength), out _)); // espacios exteriores tolerados
        Assert.False(RackPulseUriParser.TryParse(exactly + new string('/', RackPulseUriParser.MaxLength), out _));

        var random = new Random(216);
        const string alphabet = "rackpulse:/?#%@\\ -0123456789abcdefABCDEF{}\u00e9\u200b\t";
        for (var i = 0; i < 2_000; i++)
        {
            var chars = new char[random.Next(0, 80)];
            for (var j = 0; j < chars.Length; j++) chars[j] = alphabet[random.Next(alphabet.Length)];
            var text = (random.Next(3) == 0 ? "rackpulse://" : string.Empty) + new string(chars);
            var ex = Record.Exception(() => RackPulseUriParser.TryParse(text, out _));
            Assert.Null(ex);
        }
    }

    // =====================================================================================================
    // ORC-216 · notas del local (UpdateSiteAsync) y borrado (DeleteSiteAsync) sobre SQLite real
    // =====================================================================================================

    [Fact]
    public async Task UpdateSite_PersistsNotes_WithoutTouchingOtherFields()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await fx.SwitchToAsync("Laura Gómez");
        var hq = await fx.SiteAsync(HqSiteName);
        var before = await LoadSiteAsync(fx, hq.Value);
        var sites = fx.Get<ISiteCommandService>();

        const string notes = "Acceso por muelle 2 · llave en recepción\r\nCPD: código «4321»; \"no fumar\"";
        var updated = await sites.UpdateSiteAsync(hq, Draft(before, notes));

        Assert.True(updated.Succeeded, updated.ToString());
        var after = await LoadSiteAsync(fx, hq.Value);
        Assert.Equal(notes, after.Notes);
        Assert.Equal(before.Name, after.Name);
        Assert.Equal(before.Address, after.Address);
        Assert.Equal(before.City, after.City);
        Assert.Equal(before.Status, after.Status);
        Assert.Equal(before.Latitude, after.Latitude);
        Assert.Equal(before.Longitude, after.Longitude);
        Assert.Equal(before.SortOrder, after.SortOrder);
        Assert.Equal(before.FloorCount, after.FloorCount);

        // Notas en blanco se guardan como nulas; el resto sigue intacto.
        Assert.True((await sites.UpdateSiteAsync(hq, Draft(before, "   "))).Succeeded);
        var cleared = await LoadSiteAsync(fx, hq.Value);
        Assert.Null(cleared.Notes);
        Assert.Equal(before with { Notes = null }, cleared);
    }

    [Fact]
    public async Task UpdateSite_RejectsUnknownSiteAndInvalidCoordinates_WithoutWriting()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await fx.SwitchToAsync("Laura Gómez");
        var hq = await fx.SiteAsync(HqSiteName);
        var before = await LoadSiteAsync(fx, hq.Value);
        var sites = fx.Get<ISiteCommandService>();

        var missing = await sites.UpdateSiteAsync(new SiteId(Guid.NewGuid()), Draft(before, "x") with { Name = "Otro" });
        Assert.Equal(CommandErrorCode.NotFound, missing.ErrorCode);
        var invalid = await sites.UpdateSiteAsync(hq, Draft(before, "x") with { Location = new GeoPoint(91, 0) });
        Assert.True(invalid.Failed);

        Assert.Equal(before, await LoadSiteAsync(fx, hq.Value));
    }

    [Fact]
    public async Task UpdateSite_IsDenied_ForViewerAndOutOfScopeTechnician()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var hq = await fx.SiteAsync(HqSiteName);
        var bcn = await fx.SiteAsync(BcnSiteName);
        var hqBefore = await LoadSiteAsync(fx, hq.Value);
        var bcnBefore = await LoadSiteAsync(fx, bcn.Value);

        await fx.SwitchToAsync("Sara Benítez");
        AssertDenied(await sites.UpdateSiteAsync(hq, Draft(hqBefore, "nota de lectora")));
        await fx.SwitchToAsync("Carlos Méndez");
        AssertDenied(await sites.UpdateSiteAsync(bcn, Draft(bcnBefore, "fuera de ámbito")));

        Assert.Equal(hqBefore, await LoadSiteAsync(fx, hq.Value));
        Assert.Equal(bcnBefore, await LoadSiteAsync(fx, bcn.Value));
    }

    [Fact]
    public async Task DeleteSite_WithoutScope_IsDenied_AndNothingChanges()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var hq = await fx.SiteAsync(HqSiteName);
        var bcn = await fx.SiteAsync(BcnSiteName);
        var counts = await CountsAsync(fx);

        await fx.SwitchToAsync("Carlos Méndez"); // técnico con EditRacks solo en HQ
        AssertDenied(await sites.DeleteSiteAsync(bcn, force: true));
        await fx.SwitchToAsync("Hugo Medina"); // técnico con EditRacks solo en HQ · P1
        AssertDenied(await sites.DeleteSiteAsync(hq, force: true));
        await fx.SwitchToAsync("Sara Benítez"); // lectora
        AssertDenied(await sites.DeleteSiteAsync(hq, force: true));

        Assert.Equal(counts, await CountsAsync(fx));
    }

    [Fact]
    public async Task DeleteSite_InUse_WithoutForce_Fails_ThenForceCascadesCleanly()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await fx.SwitchToAsync("Laura Gómez");
        var sites = fx.Get<ISiteCommandService>();
        var graph = fx.Get<ITraceabilityGraphService>();
        var hq = await fx.SiteAsync(HqSiteName);

        List<Guid> floorIds, placedRacks;
        int roomsOfSite, racksTotal, outletsTotal;
        await using (var db = fx.CreateDbContext())
        {
            floorIds = await db.Floors.Where(f => f.SiteId == hq.Value).Select(f => f.Id).ToListAsync();
            placedRacks = await db.Racks.Where(r => r.FloorId != null && floorIds.Contains(r.FloorId.Value)).Select(r => r.Id).ToListAsync();
            roomsOfSite = await db.Rooms.CountAsync(r => floorIds.Contains(r.FloorId));
            racksTotal = await db.Racks.CountAsync();
            outletsTotal = await db.Outlets.CountAsync();
        }
        Assert.NotEmpty(floorIds);
        Assert.NotEmpty(placedRacks);
        Assert.True(roomsOfSite > 0);

        // Sin force: InUse y nada cambia.
        var counts = await CountsAsync(fx);
        var version = graph.Version;
        var blocked = await sites.DeleteSiteAsync(hq);
        Assert.Equal(CommandErrorCode.InUse, blocked.ErrorCode);
        Assert.Contains("rack(s)/roseta(s)", blocked.ErrorMessage);
        Assert.Equal(counts, await CountsAsync(fx));
        Assert.Equal(version, graph.Version);

        // Con force: se borra el local con plantas y salas; racks y rosetas sobreviven sin colocar.
        var deleted = await sites.DeleteSiteAsync(hq, force: true);
        Assert.True(deleted.Succeeded, deleted.ToString());
        Assert.True(graph.Version > version, "Borrar un local debe invalidar el grafo de trazabilidad.");

        await using (var db = fx.CreateDbContext())
        {
            Assert.False(await db.Sites.AnyAsync(s => s.Id == hq.Value));
            Assert.Equal(0, await db.Floors.CountAsync(f => floorIds.Contains(f.Id)));
            Assert.Equal(0, await db.Rooms.CountAsync(r => floorIds.Contains(r.FloorId)));
            Assert.Equal(racksTotal, await db.Racks.CountAsync());
            Assert.Equal(outletsTotal, await db.Outlets.CountAsync());
            var orphans = await db.Racks.Where(r => placedRacks.Contains(r.Id)).Select(r => new { r.FloorId, r.RoomId }).ToListAsync();
            Assert.All(orphans, r =>
            {
                Assert.Null(r.FloorId);
                Assert.Null(r.RoomId);
            });
            Assert.True(await db.ActivityEntries.AnyAsync(e => e.Target == HqSiteName && e.Message.StartsWith("Local eliminado")));
        }
        Assert.Empty(await ForeignKeyViolationsAsync(fx));

        // Las lecturas siguen funcionando tras la cascada.
        Assert.DoesNotContain(await fx.Get<RackPulse.Contracts.Services.ISiteQueryService>().GetSitesAsync(), s => s.Id == hq);
        Assert.NotNull(await fx.Get<RackPulse.Contracts.Services.IRackQueryService>().GetRackAsync(new RackId(placedRacks[0])));
    }

    [Fact]
    public async Task DeleteSite_EmptySite_SucceedsWithoutForce_AndUnknownIsNotFound()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await fx.SwitchToAsync("Laura Gómez");
        var sites = fx.Get<ISiteCommandService>();
        var (site, _) = await fx.NewSiteWithFloorAsync("Sede Efímera");

        var deleted = await sites.DeleteSiteAsync(site.Id);

        Assert.True(deleted.Succeeded, deleted.ToString());
        await using (var db = fx.CreateDbContext())
        {
            Assert.False(await db.Sites.AnyAsync(s => s.Id == site.Id.Value));
            Assert.False(await db.Floors.AnyAsync(f => f.SiteId == site.Id.Value));
        }
        Assert.Empty(await ForeignKeyViolationsAsync(fx));
        Assert.Equal(CommandErrorCode.NotFound, (await sites.DeleteSiteAsync(site.Id)).ErrorCode);
    }

    // =====================================================================================================
    // ORC-217 · NominatimGeocodingService (HttpMessageHandler simulado, cero red)
    // =====================================================================================================

    private const string SampleJson = """
        [
          {
            "place_id": 1,
            "lat": "40.4165000",
            "lon": "-3.7063000",
            "display_name": "Calle Mayor, 1, Sol, Centro, Madrid, Comunidad de Madrid, 28013, España",
            "boundingbox": ["40.4164", "40.4166", "-3.7064", "-3.7062"],
            "address": { "road": "Calle Mayor", "house_number": "1", "postcode": "28013", "city": "Madrid", "country": "España" }
          },
          {
            "lat": 41.387,
            "lon": 2.1701,
            "display_name": "Plaça de Catalunya, Barcelona",
            "boundingbox": ["41.386", "41.388", "2.169"],
            "address": { "pedestrian": "Plaça de Catalunya", "town": "Barcelona" }
          },
          { "lat": "40.1", "display_name": "sin longitud" },
          { "lat": "abc", "lon": "-3.7", "display_name": "latitud no numérica" },
          { "lat": "95", "lon": "0", "display_name": "latitud fuera de rango" },
          { "lat": "40", "lon": "-3", "display_name": "   " },
          { "lat": "40,5", "lon": "-3,7", "display_name": "coma decimal (no invariante)" },
          "texto suelto",
          42,
          null,
          { "lat": "1.5", "lon": "2.5", "display_name": "Sin caja", "boundingbox": "roto", "address": [] }
        ]
        """;

    [Fact]
    public async Task Nominatim_SendsIdentifyingUserAgent_AndJsonV2Url()
    {
        var handler = new FakeHandler((_, _) => Json(SampleJson));
        using var sut = new NominatimGeocodingService(new HttpClient(handler), TimeSpan.Zero);

        await sut.SearchAddressAsync("  Calle   Mayor 1,  Madrid ", limit: 50);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.StartsWith(NominatimGeocodingService.SearchEndpoint + "?", request.Uri.AbsoluteUri, StringComparison.Ordinal);
        Assert.Contains("format=jsonv2&addressdetails=1", request.Uri.Query, StringComparison.Ordinal);
        Assert.Contains("limit=10", request.Uri.Query, StringComparison.Ordinal); // acotado a 1–10
        Assert.Contains("q=Calle%20Mayor%201%2C%20Madrid", request.Uri.Query, StringComparison.Ordinal); // normalizada y escapada
        Assert.StartsWith("RackPulse/", request.UserAgent, StringComparison.Ordinal);
        Assert.Equal(NominatimGeocodingService.UserAgent, request.UserAgent);
        Assert.Contains("application/json", request.Accept, StringComparison.Ordinal);
        Assert.StartsWith("es", request.AcceptLanguage, StringComparison.Ordinal);
        Assert.Equal(1, sut.RequestCount);
    }

    [Fact]
    public async Task Nominatim_ParsesValidEntries_InvariantCulture_IgnoringCorruptOnes()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-ES"); // «,» decimal: el parseo debe ser invariante
        try
        {
            using var sut = new NominatimGeocodingService(new HttpClient(new FakeHandler((_, _) => Json(SampleJson))), TimeSpan.Zero);

            var response = await sut.SearchAddressAsync("Calle Mayor", limit: 10);

            Assert.False(response.IsOfflineFallback);
            Assert.Null(response.Notice);
            Assert.Equal(new[] { "Calle Mayor, 1, Sol, Centro, Madrid, Comunidad de Madrid, 28013, España", "Plaça de Catalunya, Barcelona", "Sin caja" },
                response.Results.Select(r => r.DisplayName).ToArray());

            var mayor = response.Results[0];
            Assert.Equal(40.4165, mayor.Latitude, 10);
            Assert.Equal(-3.7063, mayor.Longitude, 10);
            Assert.Equal(new GeoBoundingBox(40.4164, 40.4166, -3.7064, -3.7062), mayor.BoundingBox);
            Assert.Equal("Calle Mayor 1, 28013 Madrid, España", mayor.AddressSummary);

            var bcn = response.Results[1];
            Assert.Equal(41.387, bcn.Latitude, 10);
            Assert.Equal(2.1701, bcn.Longitude, 10);
            Assert.Null(bcn.BoundingBox); // solo 3 valores
            Assert.Equal("Plaça de Catalunya, Barcelona", bcn.AddressSummary);

            Assert.Null(response.Results[2].BoundingBox);
            Assert.Null(response.Results[2].AddressSummary);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ \"error\": \"x\" }")]
    [InlineData("<html>bloqueado</html>")]
    [InlineData("[ {\"lat\": ")]
    public void Nominatim_ParseResults_InvalidDocuments_ReturnNullWithoutThrowing(string? json)
        => Assert.Null(NominatimGeocodingService.ParseResults(json));

    [Fact]
    public void Nominatim_ParseResults_RespectsLimit_AndEmptyArray()
    {
        Assert.Empty(NominatimGeocodingService.ParseResults("[]")!);
        Assert.Single(NominatimGeocodingService.ParseResults(SampleJson, limit: 1)!);
    }

    [Fact]
    public async Task Nominatim_NoMatches_ReturnsEmptyWithNotice_NotOffline()
    {
        using var sut = new NominatimGeocodingService(new HttpClient(new FakeHandler((_, _) => Json("[]"))), TimeSpan.Zero);

        var response = await sut.SearchAddressAsync("Calle Inexistente 999");

        Assert.Empty(response.Results);
        Assert.False(response.IsOfflineFallback);
        Assert.False(string.IsNullOrWhiteSpace(response.Notice));
    }

    [Fact]
    public async Task Nominatim_Cache_SecondIdenticalQuery_DoesNotHitNetwork_UntilTtlExpires()
    {
        var clock = new ManualTimeProvider();
        var handler = new FakeHandler((_, _) => Json(SampleJson));
        using var sut = new NominatimGeocodingService(new HttpClient(handler), TimeSpan.Zero, timeProvider: clock);

        var first = await sut.SearchAddressAsync("Calle Mayor");
        var second = await sut.SearchAddressAsync("  calle   MAYOR ");   // misma clave normalizada (mayúsculas/espacios)
        Assert.Equal(1, sut.RequestCount);
        Assert.Same(first.Results, second.Results);
        Assert.False(second.IsOfflineFallback);

        await sut.SearchAddressAsync("Calle Mayor", limit: 3); // otro límite → otra clave
        Assert.Equal(2, sut.RequestCount);

        clock.Advance(NominatimGeocodingService.CacheTtl - TimeSpan.FromSeconds(1));
        await sut.SearchAddressAsync("Calle Mayor");
        Assert.Equal(2, sut.RequestCount);

        clock.Advance(TimeSpan.FromSeconds(2)); // caducada
        await sut.SearchAddressAsync("Calle Mayor");
        Assert.Equal(3, sut.RequestCount);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Nominatim_RateLimit_WaitsMinimumIntervalBetweenRealRequests()
    {
        var clock = new ManualTimeProvider { AutoAdvanceTimers = true };
        var interval = TimeSpan.FromSeconds(1.1);
        var sent = new List<DateTimeOffset>();
        var handler = new FakeHandler((_, _) =>
        {
            lock (sent) sent.Add(clock.GetUtcNow());
            return Json(SampleJson);
        });
        using var sut = new NominatimGeocodingService(new HttpClient(handler), interval, timeProvider: clock);

        await sut.SearchAddressAsync("Madrid centro");
        await sut.SearchAddressAsync("Barcelona centro"); // inmediata → espera el intervalo completo
        await sut.SearchAddressAsync("Madrid centro");    // caché → ni espera ni red
        clock.Advance(TimeSpan.FromSeconds(5));
        await sut.SearchAddressAsync("Valencia centro");  // ya pasó el intervalo → sin espera

        Assert.Equal(3, sut.RequestCount);
        Assert.Equal(3, sent.Count);
        Assert.True(sent[1] - sent[0] >= interval, $"Separación {sent[1] - sent[0]} < {interval}");
        Assert.Equal(new[] { interval }, clock.RequestedDelays.ToArray());

        // Peticiones concurrentes se serializan: cada una respeta el intervalo respecto a la anterior.
        sent.Clear();
        clock.RequestedDelays.Clear();
        await Task.WhenAll(
            sut.SearchAddressAsync("Sevilla centro"),
            sut.SearchAddressAsync("Bilbao centro"),
            sut.SearchAddressAsync("Zaragoza centro"));
        Assert.Equal(6, sut.RequestCount);
        var ordered = sent.OrderBy(t => t).ToArray();
        for (var i = 1; i < ordered.Length; i++)
        {
            Assert.True(ordered[i] - ordered[i - 1] >= interval, $"Separación {ordered[i] - ordered[i - 1]} < {interval}");
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ab")]
    [InlineData(" ab ")]
    public async Task Nominatim_EmptyOrShortQuery_ReturnsEmpty_WithoutRequests(string? query)
    {
        var handler = new FakeHandler((_, _) => throw new InvalidOperationException("No debe llamarse a la red."));
        using var sut = new NominatimGeocodingService(new HttpClient(handler), TimeSpan.Zero);

        var response = await sut.SearchAddressAsync(query!);

        Assert.Same(GeocodingSearchResponse.Empty, response);
        Assert.Equal(0, sut.RequestCount);
        Assert.Empty(handler.Requests);
    }

    public static TheoryData<string> OfflineScenarios => new() { "429", "500", "503", "403", "network", "timeout", "badjson" };

    [Theory]
    [MemberData(nameof(OfflineScenarios))]
    public async Task Nominatim_Failures_DegradeToOfflineFallback_WithoutThrowing(string scenario)
    {
        using var sut = new NominatimGeocodingService(new HttpClient(Failing(scenario)), TimeSpan.Zero, timeout: TimeSpan.FromMilliseconds(100));

        var response = await sut.SearchAddressAsync("Calle Mayor 1");

        Assert.True(response.IsOfflineFallback);
        Assert.Empty(response.Results);
        Assert.False(string.IsNullOrWhiteSpace(response.Notice));
        Assert.Contains("manualmente", response.Notice, StringComparison.Ordinal);
        Assert.Equal(1, sut.RequestCount);
        if (scenario == "429") Assert.Contains("demasiadas peticiones", response.Notice, StringComparison.Ordinal);
        if (scenario == "timeout") Assert.Contains("a tiempo", response.Notice, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(OfflineScenarios))]
    public async Task Nominatim_Failures_ReturnStaleCachedResults_WhenAvailable(string scenario)
    {
        var clock = new ManualTimeProvider();
        var fail = false;
        var failing = Failing(scenario);
        var handler = new FakeHandler((req, ct) => fail ? failing.Respond(req, ct) : Json(SampleJson));
        using var sut = new NominatimGeocodingService(new HttpClient(handler), TimeSpan.Zero, TimeSpan.FromMilliseconds(100), clock);

        var fresh = await sut.SearchAddressAsync("Calle Mayor");
        Assert.False(fresh.IsOfflineFallback);
        clock.Advance(NominatimGeocodingService.CacheTtl + TimeSpan.FromMinutes(1));
        fail = true;

        var stale = await sut.SearchAddressAsync("Calle Mayor");

        Assert.True(stale.IsOfflineFallback);
        Assert.Equal(fresh.Results, stale.Results);
        Assert.Contains("guardados anteriormente", stale.Notice, StringComparison.Ordinal);
        Assert.Equal(2, sut.RequestCount);

        // Sin caché previa para otra consulta: offline vacío.
        var other = await sut.SearchAddressAsync("Gran Vía Bilbao");
        Assert.True(other.IsOfflineFallback);
        Assert.Empty(other.Results);
    }

    [Fact]
    public async Task Nominatim_CallerCancellation_Propagates()
    {
        var handler = new FakeHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var sut = new NominatimGeocodingService(new HttpClient(handler), TimeSpan.Zero, TimeSpan.FromMinutes(5));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.SearchAddressAsync("Calle Mayor", ct: cts.Token));
    }

    [Theory]
    [InlineData("  Calle   Mayor \t 1 ", "Calle Mayor 1")]
    [InlineData("\n", "")]
    [InlineData(null, "")]
    public void Nominatim_NormalizeQuery_CollapsesWhitespace(string? input, string expected)
        => Assert.Equal(expected, NominatimGeocodingService.NormalizeQuery(input));

    // =====================================================================================================
    // ORC-217 · MockGeocodingService
    // =====================================================================================================

    [Fact]
    public async Task MockGeocoding_IsDeterministic_AccentInsensitive_AndSimulatesOffline()
    {
        var sut = new MockGeocodingService();

        var a = await sut.SearchAddressAsync("madrid");
        var b = await sut.SearchAddressAsync("  MADRID ");
        Assert.False(a.IsOfflineFallback);
        Assert.Equal(3, a.Results.Count);
        Assert.Equal(a.Results, b.Results);
        Assert.All(a.Results, r =>
        {
            Assert.Contains("Madrid", r.DisplayName, StringComparison.Ordinal);
            Assert.NotNull(r.BoundingBox);
            Assert.InRange(r.Latitude, r.BoundingBox!.South, r.BoundingBox.North);
            Assert.InRange(r.Longitude, r.BoundingBox.West, r.BoundingBox.East);
        });

        Assert.Single((await sut.SearchAddressAsync("valencia")).Results);   // «València» sin tilde
        Assert.Single((await sut.SearchAddressAsync("castellana, madrid")).Results);
        Assert.Equal(2, (await sut.SearchAddressAsync("madrid", limit: 2)).Results.Count);
        Assert.Single((await sut.SearchAddressAsync("madrid", limit: 0)).Results); // acotado a ≥ 1

        var none = await sut.SearchAddressAsync("Atlántida");
        Assert.Empty(none.Results);
        Assert.False(none.IsOfflineFallback);
        Assert.NotNull(none.Notice);

        var offline = await sut.SearchAddressAsync("  OFFLINE ");
        Assert.True(offline.IsOfflineFallback);
        Assert.Empty(offline.Results);
        Assert.False(string.IsNullOrWhiteSpace(offline.Notice));

        Assert.Same(GeocodingSearchResponse.Empty, await sut.SearchAddressAsync("ab"));
        Assert.Same(GeocodingSearchResponse.Empty, await sut.SearchAddressAsync(null!));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.SearchAddressAsync("madrid", ct: cts.Token));
    }

    // =====================================================================================================
    // Utilidades
    // =====================================================================================================

    private sealed record SiteSnapshot(string Name, string Address, string City, string Status, double Latitude, double Longitude, string? Notes, int SortOrder, int FloorCount);

    private static SiteDraft Draft(SiteSnapshot s, string? notes) => new(s.Name, s.Address, s.City, s.Status, new GeoPoint(s.Latitude, s.Longitude), notes);

    private static async Task<SiteSnapshot> LoadSiteAsync(SqliteTestFixture fx, Guid id)
    {
        await using var db = fx.CreateDbContext();
        var s = await db.Sites.AsNoTracking().SingleAsync(x => x.Id == id);
        return new SiteSnapshot(s.Name, s.Address, s.City, s.Status, s.Latitude, s.Longitude, s.Notes, s.SortOrder,
            await db.Floors.CountAsync(f => f.SiteId == id));
    }

    private static async Task<string> CountsAsync(SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        return string.Join("|",
            await db.Sites.CountAsync(), await db.Floors.CountAsync(), await db.Rooms.CountAsync(), await db.Racks.CountAsync(r => r.FloorId != null),
            await db.Outlets.CountAsync(), await db.CableRuns.CountAsync());
    }

    private static async Task<List<string>> ForeignKeyViolationsAsync(SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_key_check";
        var violations = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) violations.Add($"{reader.GetValue(0)}#{reader.GetValue(1)}→{reader.GetValue(2)}");
        return violations;
    }

    private static Task<HttpResponseMessage> Json(string body, HttpStatusCode status = HttpStatusCode.OK)
        => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private static FakeHandler Failing(string scenario) => new(async (_, ct) =>
    {
        switch (scenario)
        {
            case "429": return await Json("{}", HttpStatusCode.TooManyRequests);
            case "500": return await Json("oops", HttpStatusCode.InternalServerError);
            case "503": return await Json("", HttpStatusCode.ServiceUnavailable);
            case "403": return await Json("", HttpStatusCode.Forbidden);
            case "network": throw new HttpRequestException("Sin conexión (simulado).");
            case "timeout":
                await Task.Delay(Timeout.Infinite, ct); // solo termina al vencer el timeout interno del servicio
                throw new InvalidOperationException("inalcanzable");
            case "badjson": return await Json("{ \"no\": \"es un array\" }");
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    });

    private sealed record CapturedRequest(HttpMethod Method, Uri Uri, string UserAgent, string Accept, string AcceptLanguage);

    /// <summary>Manejador HTTP en memoria: nunca toca la red y registra cada petición.</summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;
        private readonly List<CapturedRequest> _requests = new();

        public FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) => _respond = respond;

        public IReadOnlyList<CapturedRequest> Requests
        {
            get
            {
                lock (_requests) return _requests.ToArray();
            }
        }

        public Task<HttpResponseMessage> Respond(HttpRequestMessage request, CancellationToken ct) => _respond(request, ct);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (_requests)
            {
                _requests.Add(new CapturedRequest(request.Method, request.RequestUri!, request.Headers.UserAgent.ToString(),
                    request.Headers.Accept.ToString(), request.Headers.AcceptLanguage.ToString()));
            }
            return _respond(request, cancellationToken);
        }
    }

    /// <summary>
    /// Reloj sintético: <see cref="Advance"/> mueve el tiempo a mano. Con <see cref="AutoAdvanceTimers"/>, cada temporizador
    /// que pide el servicio (la espera del rate limit) avanza el reloj lo solicitado y dispara al instante: sin esperas reales.
    /// </summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly object _lock = new();
        private DateTimeOffset _now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

        public bool AutoAdvanceTimers { get; init; }

        public List<TimeSpan> RequestedDelays { get; } = new();

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock) return _now;
        }

        public void Advance(TimeSpan delta)
        {
            lock (_lock) _now += delta;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (!AutoAdvanceTimers) throw new InvalidOperationException("Temporizador inesperado en un test sin rate limit.");
            lock (RequestedDelays) RequestedDelays.Add(dueTime);
            Advance(dueTime);
            ThreadPool.UnsafeQueueUserWorkItem(_ => callback(state), null);
            return new NoopTimer();
        }

        private sealed class NoopTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
