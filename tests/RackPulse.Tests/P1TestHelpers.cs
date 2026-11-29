using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Core.Geometry;

namespace RackPulse.Tests;

/// <summary>Atajos sobre la semilla demo para las suites P1 (locales, plantas, usuarios y altas rápidas).</summary>
internal static class P1TestHelpers
{
    public const string HqSiteName = "HQ Madrid · Sede Central";
    public const string BcnSiteName = "Delegación Barcelona";
    public const string HqP0Name = "P0 · Planta baja";
    public const string HqP1Name = "P1 · Producción";
    public const string HqP2Name = "P2 · Administración";

    /// <summary>Local por nombre visible.</summary>
    public static async Task<SiteId> SiteAsync(this SqliteTestFixture fx, string name)
    {
        await using var db = fx.CreateDbContext();
        return new SiteId(await db.Sites.AsNoTracking().Where(s => s.Name == name).Select(s => s.Id).SingleAsync());
    }

    /// <summary>Planta por local y nombre.</summary>
    public static async Task<FloorId> FloorAsync(this SqliteTestFixture fx, string siteName, string floorName)
    {
        await using var db = fx.CreateDbContext();
        return new FloorId(await db.Floors.AsNoTracking()
            .Where(f => f.Site!.Name == siteName && f.Name == floorName).Select(f => f.Id).SingleAsync());
    }

    /// <summary>Habitación (no DEFAULT) por planta y nombre.</summary>
    public static async Task<RoomId> RoomAsync(this SqliteTestFixture fx, FloorId floor, string roomName)
    {
        await using var db = fx.CreateDbContext();
        return new RoomId(await db.Rooms.AsNoTracking()
            .Where(r => r.FloorId == floor.Value && r.Name == roomName && !r.IsDefault).Select(r => r.Id).SingleAsync());
    }

    /// <summary>Cambia la sesión al usuario activo con ese nombre.</summary>
    public static async Task<UserDto> SwitchToAsync(this SqliteTestFixture fx, string userName)
    {
        var session = fx.Get<ICurrentUserService>();
        var user = (await session.GetAvailableUsersAsync()).Single(u => u.Name == userName);
        var switched = await session.SwitchUserAsync(user.Id);
        Assert.True(switched.Succeeded, switched.ToString());
        return switched.Value!;
    }

    /// <summary>Primer switch del rack indicado.</summary>
    public static async Task<RackDeviceDto> SwitchOfRackAsync(this SqliteTestFixture fx, string rackName)
    {
        var rack = await fx.Get<IRackQueryService>().GetRackAsync(await fx.RackAsync(rackName));
        return rack!.Devices.First(d => d.Kind == DeviceKind.Switch);
    }

    /// <summary>Crea un local con una planta (y su DEFAULT) de 800×600 a la escala indicada.</summary>
    public static async Task<(SiteDto Site, FloorDto Floor)> NewSiteWithFloorAsync(this SqliteTestFixture fx, string siteName, double pxPerMeter = 20)
    {
        var sites = fx.Get<ISiteCommandService>();
        var site = await sites.CreateSiteAsync(new SiteDraft(siteName, "Calle Test 1", "Madrid", "Operativo", new GeoPoint(40.4, -3.7)));
        Assert.True(site.Succeeded, site.ToString());
        var floor = await sites.CreateFloorAsync(new FloorDraft(site.Value!.Id, "P0", 0, 800, 600, pxPerMeter));
        Assert.True(floor.Succeeded, floor.ToString());
        return (site.Value, floor.Value!);
    }

    /// <summary>Contorno rectangular.</summary>
    public static IReadOnlyList<PlanPoint> Rect(double x, double y, double w, double h)
        => RoomGeometryHelper.RectToPolygon(new PlanRect(x, y, w, h));

    /// <summary>Afirma que el resultado es un rechazo de permisos con el código dado.</summary>
    public static void AssertDenied(CommandResult result, string code = PermissionErrorCode.Forbidden)
    {
        Assert.True(result.Failed, "Se esperaba un rechazo de permisos y el comando tuvo éxito.");
        Assert.Equal(code, result.ErrorCode);
    }
}
