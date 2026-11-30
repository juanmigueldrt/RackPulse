using System.Globalization;
using System.Reflection;
using System.Xml.Linq;
using Microsoft.UI.Dispatching;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Localization;
using RackPulse.Contracts.Security;
using RackPulse.Core.CommandPalette;

namespace RackPulse.App.Services;

/// <summary>
/// P3 · ORC-222 — Localización de la App («es-ES»/«en-US»).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Las vistas usan <c>x:Uid</c> contra <c>Strings/{idioma}/Resources.resw</c> (PRI de MRT Core).</item>
/// <item><see cref="GetString(string)"/> intenta MRT Core (<c>Microsoft.Windows.ApplicationModel.Resources</c>) con un
/// contexto fijado al idioma activo y, si no hay PRI/contexto (unpackaged, AutoVerify, pruebas) o la clave no existe,
/// usa los mismos <c>.resw</c> incrustados en el ensamblado y parseados como diccionario. Nunca lanza.</item>
/// <item>Cambiar de idioma fija las culturas .NET, <c>PrimaryLanguageOverride</c> (con try/catch: puede no estar
/// disponible sin paquete), los textos de la paleta Ctrl+K, persiste en el perfil y lanza
/// <see cref="LanguageChanged"/> en el hilo de UI para refrescar shell y página activa.</item>
/// <item>Al iniciar/cambiar de sesión (<see cref="ICurrentUserService.CurrentUserChanged"/>) aplica el idioma del
/// perfil del usuario activo.</item>
/// </list>
/// </remarks>
public sealed class LocalizationService : ILocalizationService
{
    private const string ResourceSuffix = "Resources.resw";

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> Dictionaries =
        new(LoadEmbeddedDictionaries, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly IUserLanguagePreferenceService? _preferences;
    private readonly ICurrentUserService? _session;
    private readonly object _gate = new();
    private DispatcherQueue? _dispatcher;
    private string _language = SupportedLanguages.Default;
    private bool _mrtUnavailable;
    private object? _mrtManager;

    /// <summary>Crea el servicio.</summary>
    /// <param name="preferences">Idioma por perfil (Data), o nulo.</param>
    /// <param name="session">Sesión actual, o nula.</param>
    public LocalizationService(IUserLanguagePreferenceService? preferences = null, ICurrentUserService? session = null)
    {
        _preferences = preferences;
        _session = session;
        if (_session is not null)
        {
            _session.CurrentUserChanged += Session_CurrentUserChanged;
        }
    }

    /// <inheritdoc />
    public string CurrentLanguage => _language;

    /// <inheritdoc />
    public CultureInfo CurrentCulture => SupportedLanguages.CultureOf(_language);

    /// <inheritdoc />
    public IReadOnlyList<string> AvailableLanguages => SupportedLanguages.All;

    /// <inheritdoc />
    public event EventHandler<LanguageChangedEventArgs>? LanguageChanged;

    /// <summary>Etiqueta del selector («Español (España) — es-ES»).</summary>
    /// <param name="language">Código.</param>
    /// <returns>Texto.</returns>
    public static string SelectorLabelOf(string? language) => SupportedLanguages.Normalize(language) == SupportedLanguages.English
        ? "English (US) — en-US"
        : "Español (España) — es-ES";

    /// <summary>Hilo de UI donde se lanza <see cref="LanguageChanged"/> (lo fija la ventana principal).</summary>
    /// <param name="dispatcher">Cola del hilo de UI.</param>
    public void AttachDispatcher(DispatcherQueue? dispatcher) => _dispatcher = dispatcher;

    /// <summary>Aplica la cultura del idioma activo al hilo actual (llamado en el hilo de UI al arrancar).</summary>
    public void ApplyToCurrentThread()
    {
        try
        {
            var culture = CurrentCulture;
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LocalizationService: no se pudo fijar la cultura del hilo: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public string GetString(string key) => GetString(key, _language);

    /// <inheritdoc />
    public string GetString(string key, string language)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        var normalized = SupportedLanguages.Normalize(language);
        if (TryGetFromMrt(key, normalized) is { Length: > 0 } fromPri)
        {
            return fromPri;
        }

        return Lookup(key, normalized) ?? Lookup(key, SupportedLanguages.Default) ?? key;
    }

    /// <summary>Texto del diccionario incrustado (sin MRT), o nulo si la clave no existe.</summary>
    /// <param name="key">Clave.</param>
    /// <param name="language">Idioma.</param>
    /// <returns>Texto o nulo.</returns>
    public static string? Lookup(string key, string language)
    {
        try
        {
            return Dictionaries.Value.TryGetValue(SupportedLanguages.Normalize(language), out var map) && map.TryGetValue(key, out var value)
                ? value
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<string> InitializeAsync(CancellationToken ct = default)
    {
        var language = SupportedLanguages.Default;
        try
        {
            var user = _session?.CurrentUser;
            if (user is not null)
            {
                language = _preferences is not null
                    ? await _preferences.GetPreferredLanguageAsync(user.Id, ct).ConfigureAwait(false)
                    : SupportedLanguages.Normalize(user.PreferredLanguage);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LocalizationService: no se pudo leer el idioma del perfil (se usa {language}): {ex.Message}");
        }

        Apply(language);
        return language;
    }

    /// <inheritdoc />
    public async Task<CommandResult> SetLanguageAsync(string language, bool persistForCurrentUser = true, CancellationToken ct = default)
    {
        if (!IsRecognized(language))
        {
            return CommandResult.Fail(
                CommandErrorCode.InvalidInput,
                string.Format(CultureInfo.InvariantCulture, "Idioma no soportado: «{0}». Disponibles: {1}.", language, string.Join(", ", SupportedLanguages.All)));
        }

        var normalized = SupportedLanguages.Normalize(language);
        Apply(normalized);

        if (!persistForCurrentUser || _preferences is null || _session?.CurrentUser is not { } user)
        {
            return CommandResult.Ok();
        }

        try
        {
            return await _preferences.SetPreferredLanguageAsync(user.Id, normalized, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return CommandResult.Fail(CommandErrorCode.Unexpected, ex.Message);
        }
    }

    /// <summary>Indica si el código corresponde a un idioma soportado (exacto o por idioma neutro: «en», «es-MX»…).</summary>
    /// <param name="language">Código.</param>
    /// <returns>Verdadero si se reconoce.</returns>
    public static bool IsRecognized(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return false;
        }

        var neutral = language.Trim().Replace('_', '-').Split('-')[0];
        return SupportedLanguages.All.Any(l => l.StartsWith(neutral + "-", StringComparison.OrdinalIgnoreCase));
    }

    private void Session_CurrentUserChanged(object? sender, CurrentUserChangedEventArgs e)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await InitializeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LocalizationService: idioma del nuevo usuario no aplicado: {ex.Message}");
            }
        });
    }

    private void Apply(string language)
    {
        var normalized = SupportedLanguages.Normalize(language);
        string previous;
        lock (_gate)
        {
            previous = _language;
            _language = normalized;
        }

        CommandPaletteStrings.Language = normalized;
        var culture = SupportedLanguages.CultureOf(normalized);
        try
        {
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LocalizationService: cultura .NET no aplicada: {ex.Message}");
        }

        SetPrimaryLanguageOverride(normalized);

        if (string.Equals(previous, normalized, StringComparison.Ordinal))
        {
            return;
        }

        var args = new LanguageChangedEventArgs(previous, normalized);
        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            Raise(args, culture);
        }
        else if (!dispatcher.TryEnqueue(() => Raise(args, culture)))
        {
            System.Diagnostics.Debug.WriteLine("LocalizationService: no se pudo encolar LanguageChanged.");
        }
    }

    private void Raise(LanguageChangedEventArgs args, CultureInfo culture)
    {
        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            LanguageChanged?.Invoke(this, args);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LocalizationService: error al refrescar la interfaz tras cambiar el idioma: {ex}");
        }
    }

    /// <summary>
    /// <c>PrimaryLanguageOverride</c> de Windows App SDK (unpackaged) y, si hay identidad de paquete, el de WinRT. Sin
    /// contexto (pruebas, AutoVerify sin PRI) simplemente no hace nada.
    /// </summary>
    private static void SetPrimaryLanguageOverride(string language)
    {
        try
        {
            Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = language;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LocalizationService: PrimaryLanguageOverride (WinAppSDK) no disponible: {ex.Message}");
        }

        try
        {
            Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = language;
        }
        catch
        {
            // Sin identidad de paquete (app unpackaged): es lo esperado.
        }
    }

    private string? TryGetFromMrt(string key, string language)
    {
        if (_mrtUnavailable)
        {
            return null;
        }

        try
        {
            var manager = (Microsoft.Windows.ApplicationModel.Resources.ResourceManager)(_mrtManager ??= new Microsoft.Windows.ApplicationModel.Resources.ResourceManager());
            var map = manager.MainResourceMap.TryGetSubtree("Resources");
            if (map is null)
            {
                _mrtUnavailable = true;
                return null;
            }

            var context = manager.CreateResourceContext();
            context.QualifierValues["Language"] = language;
            var candidate = map.TryGetValue(key.Replace('.', '/'), context);
            return candidate?.ValueAsString;
        }
        catch (Exception ex)
        {
            // Sin PRI (pruebas, ejecución sin resources.pri) o sin contexto de hilo: se usa el diccionario incrustado.
            _mrtUnavailable = true;
            System.Diagnostics.Debug.WriteLine($"LocalizationService: MRT Core no disponible, se usa el .resw incrustado: {ex.Message}");
            return null;
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LoadEmbeddedDictionaries()
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var assembly = typeof(LocalizationService).Assembly;
        foreach (var language in SupportedLanguages.All)
        {
            result[language] = LoadOne(assembly, language);
        }

        return result;
    }

    private static IReadOnlyDictionary<string, string> LoadOne(Assembly assembly, string language)
    {
        try
        {
            var name = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(ResourceSuffix, StringComparison.OrdinalIgnoreCase)
                    && n.Contains(language, StringComparison.OrdinalIgnoreCase));
            if (name is null)
            {
                return new Dictionary<string, string>();
            }

            using var stream = assembly.GetManifestResourceStream(name);
            return stream is null ? new Dictionary<string, string>() : Parse(stream);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LocalizationService: no se pudo leer {language}/Resources.resw: {ex.Message}");
            return new Dictionary<string, string>();
        }
    }

    /// <summary>Lee las parejas clave/valor de un <c>.resw</c>.</summary>
    /// <param name="stream">Contenido XML.</param>
    /// <returns>Diccionario.</returns>
    public static IReadOnlyDictionary<string, string> Parse(Stream stream)
    {
        var doc = XDocument.Load(stream);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var data in doc.Root?.Elements("data") ?? Enumerable.Empty<XElement>())
        {
            var name = (string?)data.Attribute("name");
            if (!string.IsNullOrEmpty(name))
            {
                map[name] = (string?)data.Element("value") ?? string.Empty;
            }
        }

        return map;
    }
}
