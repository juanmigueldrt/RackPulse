using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RackPulse.App.Services;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Geocoding;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Alta de local (P1 · ORC-207) con <see cref="ISiteCommandService.CreateSiteAsync"/>. Los errores de validación y los
/// del <see cref="CommandResult"/> (incluido <c>Forbidden</c>) se muestran en la InfoBar sin cerrar el diálogo; con
/// éxito el local queda en <see cref="Created"/>. El llamador fija <see cref="ContentDialog.XamlRoot"/>.
/// P2 · ORC-217: bloque «Buscar dirección (OpenStreetMap)» con <see cref="IGeocodingService"/>; al elegir un resultado
/// rellena latitud, longitud y (si estaba vacía o la puso una búsqueda anterior) la dirección. Sin red o sin resultados
/// muestra un aviso no bloqueante y las coordenadas siguen editándose a mano.
/// P3 · ORC-228: campo «Persona responsable» y modo edición (<see cref="InitializeForEdit"/>) con
/// <see cref="ISiteCommandService.UpdateSiteAsync"/>; vaciar el campo quita el responsable del local.
/// </summary>
public sealed partial class SiteEditDialog : ContentDialog
{
    /// <summary>Centro por defecto cuando no se indican coordenadas (Puerta del Sol, Madrid).</summary>
    public static readonly GeoPoint DefaultLocation = new(40.4168, -3.7038);

    private static readonly string[] Statuses = { "Operativo", "En obra", "Planificado", "Inactivo" };

    private const int GeoResultLimit = 6;

    private readonly ISiteCommandService _commands;
    private readonly IGeocodingService? _geocoding;
    private CancellationTokenSource? _geoCts;
    private string? _autoFilledAddress;
    private SiteDto? _editing;

    /// <param name="commands">Servicio de comandos de locales.</param>
    /// <param name="theme">Tema real de la página que abre el diálogo.</param>
    /// <param name="geocoding">Geocodificador (ORC-217); nulo = se resuelve de <see cref="App.Services"/> si está registrado.</param>
    public SiteEditDialog(ISiteCommandService commands, ElementTheme theme, IGeocodingService? geocoding = null)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _geocoding = geocoding ?? ResolveGeocoding();
        InitializeComponent();
        RequestedTheme = theme;
        foreach (var status in Statuses)
        {
            StatusCombo.Items.Add(status);
        }

        StatusCombo.SelectedIndex = 0;
        PopulateCategories(null);
        LatBox.Value = double.NaN;
        LonBox.Value = double.NaN;

        GeoStatusBar.IsOpen = false;
        if (_geocoding is null)
        {
            GeoQueryBox.IsEnabled = false;
            GeoSearchButton.IsEnabled = false;
            ShowGeoStatus(InfoBarSeverity.Informational, "La búsqueda de direcciones no está disponible. Introduce las coordenadas manualmente.");
        }

        Closed += (_, _) => CancelGeoSearch();
    }

    /// <summary>Local creado, o nulo si se canceló.</summary>
    public SiteDto? Created { get; private set; }

    /// <summary>Local actualizado en modo edición (P3 · ORC-228), o nulo si se canceló.</summary>
    public SiteDto? Updated { get; private set; }

    /// <summary>
    /// Pasa el diálogo a modo edición con los datos de <paramref name="site"/> (P3 · ORC-228). Llamar antes de
    /// <c>ShowAsync()</c>.
    /// </summary>
    /// <param name="site">Local a editar.</param>
    public void InitializeForEdit(SiteDto site)
    {
        ArgumentNullException.ThrowIfNull(site);
        _editing = site;
        Title = "Editar local";
        PrimaryButtonText = "Guardar";
        NameBox.Text = site.Name;
        AddressBox.Text = site.Address;
        CityBox.Text = site.City;
        var statusIndex = Array.IndexOf(Statuses, site.Status);
        if (statusIndex >= 0)
        {
            StatusCombo.SelectedIndex = statusIndex;
        }
        else
        {
            StatusCombo.SelectedIndex = -1;
            StatusCombo.Text = site.Status;
        }

        LatBox.Value = site.Location.Lat;
        LonBox.Value = site.Location.Lon;
        NotesBox.Text = site.Notes ?? string.Empty;
        ResponsibleBox.Text = site.ResponsiblePerson ?? string.Empty;
        PopulateCategories(site.Category);
    }

    /// <summary>Categoría elegida (ORC-236): clave canónica, o cadena vacía para «Sin categoría» (= quitarla al guardar).</summary>
    public string SelectedCategory => (CategoryCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;

    /// <summary>
    /// ORC-236: «Sin categoría» + <see cref="SiteCategoryCatalog.All"/> con etiquetas del idioma activo. Una categoría
    /// desconocida del local editado se conserva como opción propia (no se pierde al guardar).
    /// </summary>
    /// <param name="current">Categoría actual, o nula.</param>
    private void PopulateCategories(string? current)
    {
        var language = UiCulture.CurrentLanguage;
        CategoryCombo.Items.Clear();
        CategoryCombo.Items.Add(new ComboBoxItem
        {
            Content = UiText.Get(SiteCategoryCatalog.NoneResourceKey, SiteCategoryCatalog.NoneLabelEs),
            Tag = string.Empty,
        });
        foreach (var info in SiteCategoryCatalog.All)
        {
            CategoryCombo.Items.Add(new ComboBoxItem { Content = UiText.Get(info.ResourceKey, info.Label(language)), Tag = info.Key });
        }

        var key = SiteCategoryCatalog.Normalize(current);
        if (key is not null && SiteCategoryCatalog.Get(key) is null)
        {
            CategoryCombo.Items.Add(new ComboBoxItem { Content = key, Tag = key });
        }

        CategoryCombo.SelectedItem = CategoryCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, key ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            ?? CategoryCombo.Items[0];
    }

    /// <summary>Valida los campos y compone el borrador (o devuelve el error legible).</summary>
    /// <param name="name">Nombre.</param>
    /// <param name="address">Dirección.</param>
    /// <param name="city">Ciudad.</param>
    /// <param name="status">Estado.</param>
    /// <param name="lat">Latitud (NaN = vacía).</param>
    /// <param name="lon">Longitud (NaN = vacía).</param>
    /// <param name="notes">Notas.</param>
    /// <param name="error">Error, o nulo.</param>
    /// <param name="responsiblePerson">
    /// Persona responsable (P3 · ORC-228): nulo = conservar la actual; vacío = quitarla; otro valor se recorta.
    /// </param>
    /// <param name="category">
    /// Categoría (ORC-236): nulo = conservar la actual; vacío = quitarla; clave o etiqueta conocida → clave canónica.
    /// </param>
    /// <returns>El borrador, o nulo si hay error.</returns>
    public static SiteDraft? BuildDraft(string? name, string? address, string? city, string? status, double lat, double lon, string? notes, out string? error,
        string? responsiblePerson = null, string? category = null)
    {
        error = null;
        var cleanName = name?.Trim() ?? string.Empty;
        if (cleanName.Length == 0)
        {
            error = "El nombre del local es obligatorio.";
            return null;
        }

        var hasLat = !double.IsNaN(lat);
        var hasLon = !double.IsNaN(lon);
        if (hasLat != hasLon)
        {
            error = "Indica latitud y longitud a la vez, o deja ambas vacías.";
            return null;
        }

        if (hasLat && (lat is < -90 or > 90 || double.IsInfinity(lat)))
        {
            error = "La latitud debe estar entre -90 y 90.";
            return null;
        }

        if (hasLon && (lon is < -180 or > 180 || double.IsInfinity(lon)))
        {
            error = "La longitud debe estar entre -180 y 180.";
            return null;
        }

        var location = hasLat ? new GeoPoint(lat, lon) : DefaultLocation;
        var cleanNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        var cleanResponsible = responsiblePerson is null ? null : responsiblePerson.Trim();
        var cleanCategory = category is null ? null : SiteCategoryCatalog.Normalize(category) ?? string.Empty;
        return new SiteDraft(cleanName, address?.Trim() ?? string.Empty, city?.Trim() ?? string.Empty, status?.Trim() ?? string.Empty, location, cleanNotes,
            cleanResponsible, Category: cleanCategory);
    }

    /// <summary>Texto a geocodificar: el del buscador o, si está vacío, «Dirección, Ciudad».</summary>
    /// <param name="query">Texto del buscador.</param>
    /// <param name="address">Dirección del formulario.</param>
    /// <param name="city">Ciudad del formulario.</param>
    /// <returns>Consulta recortada (puede ser vacía).</returns>
    public static string ComposeGeoQuery(string? query, string? address, string? city)
    {
        if (!string.IsNullOrWhiteSpace(query))
        {
            return query.Trim();
        }

        var parts = new[] { address?.Trim(), city?.Trim() }.Where(p => !string.IsNullOrEmpty(p));
        return string.Join(", ", parts);
    }

    private static IGeocodingService? ResolveGeocoding()
    {
        try
        {
            return App.Services?.GetService<IGeocodingService>();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void OnGeoQueryKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            // Enter busca en lugar de pulsar el botón primario (crear local).
            e.Handled = true;
            _ = RunGeoSearchAsync();
        }
    }

    private void OnGeoSearchClick(object sender, RoutedEventArgs e) => _ = RunGeoSearchAsync();

    private async Task RunGeoSearchAsync()
    {
        if (_geocoding is null)
        {
            return;
        }

        var query = ComposeGeoQuery(GeoQueryBox.Text, AddressBox.Text, CityBox.Text);
        if (query.Length < 3)
        {
            ShowGeoStatus(InfoBarSeverity.Informational, "Escribe al menos 3 caracteres de la dirección (o rellena Dirección y Ciudad) para buscar.");
            return;
        }

        if (string.IsNullOrWhiteSpace(GeoQueryBox.Text))
        {
            GeoQueryBox.Text = query;
        }

        CancelGeoSearch();
        var cts = new CancellationTokenSource();
        _geoCts = cts;
        GeoProgress.IsActive = true;
        GeoSearchButton.IsEnabled = false;
        GeoStatusBar.IsOpen = false;
        try
        {
            var response = await _geocoding.SearchAddressAsync(query, GeoResultLimit, cts.Token).ConfigureAwait(true);
            if (!cts.IsCancellationRequested)
            {
                ShowGeoResults(response);
            }
        }
        catch (OperationCanceledException)
        {
            // Búsqueda sustituida por otra o diálogo cerrado.
        }
        catch (Exception ex)
        {
            ShowGeoResults(GeocodingSearchResponse.Offline($"No se pudo buscar la dirección ({ex.Message}). Puedes introducir la latitud y la longitud manualmente."));
        }
        finally
        {
            if (ReferenceEquals(_geoCts, cts))
            {
                _geoCts = null;
                GeoProgress.IsActive = false;
                GeoSearchButton.IsEnabled = true;
            }

            cts.Dispose();
        }
    }

    private void ShowGeoResults(GeocodingSearchResponse response)
    {
        var items = response.Results.Select(r => new GeocodingResultItem(r)).ToList();
        GeoResultsList.ItemsSource = items;
        GeoResultsList.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (response.IsOfflineFallback)
        {
            ShowGeoStatus(InfoBarSeverity.Warning, response.Notice ?? "No se pudo consultar OpenStreetMap. Puedes introducir la latitud y la longitud manualmente.");
        }
        else if (items.Count == 0)
        {
            ShowGeoStatus(InfoBarSeverity.Informational, (response.Notice ?? "No se encontraron direcciones para esa búsqueda.") + " Prueba con otra búsqueda o introduce las coordenadas manualmente.");
        }
        else if (!string.IsNullOrWhiteSpace(response.Notice))
        {
            ShowGeoStatus(InfoBarSeverity.Informational, response.Notice);
        }
        else
        {
            GeoStatusBar.IsOpen = false;
        }
    }

    private void OnGeoResultClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not GeocodingResultItem item)
        {
            return;
        }

        var result = item.Result;
        LatBox.Value = Math.Round(result.Latitude, 6);
        LonBox.Value = Math.Round(result.Longitude, 6);

        // Solo pisa la dirección si estaba vacía o la puso una búsqueda anterior (respeta la escrita a mano).
        var current = AddressBox.Text?.Trim() ?? string.Empty;
        if (current.Length == 0 || string.Equals(current, _autoFilledAddress, StringComparison.Ordinal))
        {
            var address = result.AddressSummary ?? result.DisplayName;
            if (AddressBox.MaxLength > 0 && address.Length > AddressBox.MaxLength)
            {
                address = address[..AddressBox.MaxLength].TrimEnd();
            }

            AddressBox.Text = address;
            _autoFilledAddress = address;
        }

        ShowGeoStatus(InfoBarSeverity.Success, $"Coordenadas aplicadas: {item.Coordinates}. El marcador se colocará en ese punto del mapa.");
    }

    private void ShowGeoStatus(InfoBarSeverity severity, string message)
    {
        GeoStatusBar.Severity = severity;
        GeoStatusBar.Title = string.Empty;
        GeoStatusBar.Message = message;
        GeoStatusBar.IsOpen = true;
    }

    private void CancelGeoSearch()
    {
        var cts = _geoCts;
        _geoCts = null;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ya terminada.
        }

        GeoProgress.IsActive = false;
        GeoSearchButton.IsEnabled = _geocoding is not null;
    }

    private async void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
        => await TagsPicker.InitializeAsync(RackPulse.Contracts.Tags.TagTargetKind.Site, _editing?.Id.Value).ConfigureAwait(true);

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        var status = StatusCombo.SelectedItem as string ?? StatusCombo.Text;
        var draft = BuildDraft(NameBox.Text, AddressBox.Text, CityBox.Text, status, LatBox.Value, LonBox.Value, NotesBox.Text, out var error,
            ResponsibleBox.Text ?? string.Empty, SelectedCategory);
        if (draft is null)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, error ?? "Revisa los datos del local.");
            return;
        }

        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            // Si el alta/edición ya se confirmó y solo falló el guardado de etiquetas, el reintento no repite el comando.
            var result = (Created ?? Updated) is { } saved
                ? CommandResult<SiteDto>.Ok(saved)
                : _editing is { } editing
                    ? await _commands.UpdateSiteAsync(editing.Id, draft).ConfigureAwait(true)
                    : await _commands.CreateSiteAsync(draft).ConfigureAwait(true);
            if (result.Failed || result.Value is null)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, result);
                return;
            }

            if (_editing is null)
            {
                Created = result.Value;
            }
            else
            {
                Updated = result.Value;
            }

            // ORC-259: etiquetas del local (alta o edición).
            if (await TagsPicker.SaveAsync(result.Value.Id.Value).ConfigureAwait(true) is { Failed: true } tagFailure)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, tagFailure);
            }
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, ex.Message);
        }
        finally
        {
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }
}

/// <summary>Fila de la lista de resultados de geocodificación de <see cref="SiteEditDialog"/> (ORC-217).</summary>
public sealed class GeocodingResultItem
{
    /// <param name="result">Resultado del geocodificador.</param>
    public GeocodingResultItem(GeocodingResultDto result)
    {
        Result = result ?? throw new ArgumentNullException(nameof(result));
        Title = string.IsNullOrWhiteSpace(result.AddressSummary) ? result.DisplayName : result.AddressSummary;
        Coordinates = string.Create(CultureInfo.InvariantCulture, $"({result.Latitude:0.######}, {result.Longitude:0.######})");
    }

    /// <summary>Resultado original.</summary>
    public GeocodingResultDto Result { get; }

    /// <summary>Texto principal (resumen o nombre completo).</summary>
    public string Title { get; }

    /// <summary>Coordenadas «(lat, lon)» con punto decimal.</summary>
    public string Coordinates { get; }
}
