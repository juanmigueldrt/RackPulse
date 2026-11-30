using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Naming;
using RackPulse.Contracts.Organizations;
using RackPulse.Core.Naming;

namespace RackPulse.App.ViewModels.Settings;

/// <summary>
/// Fila editable de una regla del esquema de nombres (P3 · ORC-224) con vista previa en vivo calculada con
/// <see cref="DeviceNameFormatter"/> y validación inmediata.
/// </summary>
public sealed partial class NamingRuleRowViewModel : ObservableObject
{
    /// <summary>Contexto de ejemplo de la vista previa («SW-CPD-01»).</summary>
    public static readonly NamingContext PreviewContext = new("CPD", "SALA1", "P1", "SEDE");

    private readonly NamingSchemeRuleDto _original;
    private string _prefix;
    private string _separator;
    private double _zeroPadding;
    private double _startIndex;
    private string _pattern;

    /// <summary>Crea la fila a partir de la regla resuelta.</summary>
    /// <param name="rule">Regla.</param>
    public NamingRuleRowViewModel(NamingSchemeRuleDto rule)
    {
        _original = rule ?? throw new ArgumentNullException(nameof(rule));
        _prefix = rule.Prefix;
        _separator = rule.Separator;
        _zeroPadding = rule.ZeroPadding;
        _startIndex = rule.StartIndex;
        _pattern = rule.Pattern ?? string.Empty;
    }

    /// <summary>Se lanza al editar cualquier campo.</summary>
    public event EventHandler? Edited;

    /// <summary>Categoría (<see cref="NamingCategory"/>).</summary>
    public string Category => _original.Category;

    /// <summary>Nombre visible («Switch»).</summary>
    public string DisplayName => _original.DisplayName;

    /// <summary>Grupo visible de la categoría.</summary>
    public string GroupText => Category.StartsWith(NamingCategory.DevicePrefix, StringComparison.OrdinalIgnoreCase)
        ? "Equipo de rack"
        : Category.StartsWith(NamingCategory.EndpointPrefix, StringComparison.OrdinalIgnoreCase)
            ? "Equipo final"
            : string.Equals(Category, NamingCategory.Rack, StringComparison.OrdinalIgnoreCase) ? "Rack" : "Toma de red";

    /// <summary>Patrón por defecto de la categoría (marca de agua del campo).</summary>
    public string DefaultPattern => NamingSchemeDefaults.DefaultPatternFor(Category);

    /// <summary>Prefijo.</summary>
    public string Prefix
    {
        get => _prefix;
        set => SetField(ref _prefix, value ?? string.Empty);
    }

    /// <summary>Separador.</summary>
    public string Separator
    {
        get => _separator;
        set => SetField(ref _separator, value ?? string.Empty);
    }

    /// <summary>Relleno de ceros (NumberBox 1–6; 0 admitido por contrato).</summary>
    public double ZeroPadding
    {
        get => _zeroPadding;
        set => SetField(ref _zeroPadding, double.IsNaN(value) ? 0 : Math.Round(value));
    }

    /// <summary>Índice inicial (NumberBox ≥ 0).</summary>
    public double StartIndex
    {
        get => _startIndex;
        set => SetField(ref _startIndex, double.IsNaN(value) ? 0 : Math.Round(value));
    }

    /// <summary>Patrón opcional (vacío = el de la categoría).</summary>
    public string Pattern
    {
        get => _pattern;
        set => SetField(ref _pattern, value ?? string.Empty);
    }

    /// <summary>Regla con los valores editados.</summary>
    public NamingSchemeRuleDto Rule => _original with
    {
        Prefix = _prefix.Trim(),
        Separator = _separator.Trim(),
        ZeroPadding = (int)Math.Clamp(_zeroPadding, -1, 99),
        StartIndex = (int)Math.Clamp(_startIndex, -1, int.MaxValue - 100_001),
        Pattern = string.IsNullOrWhiteSpace(_pattern) ? null : _pattern.Trim(),
    };

    /// <summary>Error de validación, o nulo.</summary>
    public string? Error => Validate(Rule);

    /// <summary>Indica si la regla es válida.</summary>
    public bool IsValid => Error is null;

    /// <summary>Vista previa en vivo (dos primeros nombres) o el error.</summary>
    public string PreviewText
    {
        get
        {
            var rule = Rule;
            if (Validate(rule) is { } error)
            {
                return error;
            }

            var start = Math.Max(0, rule.StartIndex);
            return $"{DeviceNameFormatter.Format(rule, PreviewContext, start)}, {DeviceNameFormatter.Format(rule, PreviewContext, start + 1)}…";
        }
    }

    /// <summary>Visibilidad del aviso de error.</summary>
    public Visibility ErrorVisibility => IsValid ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Opacidad de la vista previa (atenuada si hay error).</summary>
    public double PreviewOpacity => IsValid ? 1.0 : 0.85;

    /// <summary>Indica si la fila tiene cambios sin guardar.</summary>
    public bool IsDirty => Rule != Normalized(_original);

    /// <summary>Marca de cambios para la fila.</summary>
    public Visibility DirtyVisibility => IsDirty ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Validación de la UI: la del formateador más longitudes y caracteres seguros (espejo del servicio).</summary>
    /// <param name="rule">Regla.</param>
    /// <returns>Error, o nulo.</returns>
    public static string? Validate(NamingSchemeRuleDto rule)
    {
        if (DeviceNameFormatter.Validate(rule) is { } error)
        {
            return error;
        }

        if (!SafePart(rule.Prefix) || !SafePart(rule.Separator))
        {
            return "Prefijo y separador: solo letras, números y . _ - / # (sin espacios).";
        }

        if (rule.Pattern is { } pattern)
        {
            var i = 0;
            while ((i = pattern.IndexOf('{', i)) >= 0)
            {
                var end = pattern.IndexOf('}', i);
                var token = end < 0 ? pattern[i..] : pattern.Substring(i, end - i + 1);
                if (!DeviceNameFormatter.Tokens.Contains(token, StringComparer.Ordinal))
                {
                    return $"Token desconocido {token}.";
                }

                i = end < 0 ? pattern.Length : end + 1;
            }
        }

        var sample = DeviceNameFormatter.Format(rule, PreviewContext, Math.Max(0, rule.StartIndex));
        return sample.Length switch
        {
            0 => "La regla genera nombres vacíos.",
            > 64 => "Nombres demasiado largos (máx. 64).",
            _ => null,
        };
    }

    private static bool SafePart(string? value) =>
        string.IsNullOrEmpty(value) || value.All(c => (char.IsLetterOrDigit(c) && !char.IsControl(c)) || c is '-' or '_' or '.' or '/' or '#');

    private static NamingSchemeRuleDto Normalized(NamingSchemeRuleDto rule) => rule with
    {
        Prefix = rule.Prefix.Trim(),
        Separator = rule.Separator.Trim(),
        Pattern = string.IsNullOrWhiteSpace(rule.Pattern) ? null : rule.Pattern.Trim(),
    };

    private void SetField<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!SetProperty(ref field, value, name))
        {
            return;
        }

        OnPropertyChanged(nameof(Rule));
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(IsValid));
        OnPropertyChanged(nameof(PreviewText));
        OnPropertyChanged(nameof(ErrorVisibility));
        OnPropertyChanged(nameof(PreviewOpacity));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(DirtyVisibility));
        Edited?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// Configuración del esquema de nombres (P3 · ORC-224), lista para alojarse en <c>SettingsPage</c> mediante
/// <c>NamingSchemeSettingsPanel</c>. Edita las reglas resueltas de la organización activa y las guarda en su ámbito;
/// «Restablecer» borra las reglas propias de la organización (vuelve a heredar las globales semilla).
/// </summary>
public sealed partial class NamingSchemeSettingsViewModel : ObservableObject
{
    private readonly INamingSchemeService _naming;
    private readonly IActiveOrganizationContext? _organization;
    private OrganizationId? _organizationId;
    private bool _isBusy;
    private bool _hasChanges;
    private string? _loadError;

    /// <summary>Crea el ViewModel.</summary>
    /// <param name="naming">Servicio de esquema de nombres.</param>
    /// <param name="organization">Organización activa, o nula (reglas globales).</param>
    public NamingSchemeSettingsViewModel(INamingSchemeService naming, IActiveOrganizationContext? organization = null)
    {
        _naming = naming ?? throw new ArgumentNullException(nameof(naming));
        _organization = organization;
    }

    /// <summary>Reglas editables, una por categoría.</summary>
    public ObservableCollection<NamingRuleRowViewModel> Rules { get; } = new();

    /// <summary>Organización cuyas reglas se editan (nula = globales).</summary>
    public OrganizationId? OrganizationId
    {
        get => _organizationId;
        private set
        {
            if (SetProperty(ref _organizationId, value))
            {
                OnPropertyChanged(nameof(ScopeText));
            }
        }
    }

    /// <summary>Ámbito legible.</summary>
    public string ScopeText => _organizationId is null
        ? "Reglas globales (todas las organizaciones)."
        : $"Se aplica a la organización activa{(_organization?.Current?.Name is { Length: > 0 } name ? $" «{name}»" : string.Empty)}. Restablecer vuelve a las reglas globales.";

    /// <summary>Operación en curso.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanSave));
                OnPropertyChanged(nameof(CanReset));
            }
        }
    }

    /// <summary>Hay cambios sin guardar.</summary>
    public bool HasChanges
    {
        get => _hasChanges;
        private set
        {
            if (SetProperty(ref _hasChanges, value))
            {
                OnPropertyChanged(nameof(CanSave));
                OnPropertyChanged(nameof(ChangesText));
            }
        }
    }

    /// <summary>Se puede guardar (cambios, todas válidas y sin operación en curso).</summary>
    public bool CanSave => !_isBusy && _hasChanges && Rules.All(r => r.IsValid);

    /// <summary>Se puede restablecer.</summary>
    public bool CanReset => !_isBusy && Rules.Count > 0;

    /// <summary>Resumen de cambios pendientes.</summary>
    public string ChangesText
    {
        get
        {
            var dirty = Rules.Count(r => r.IsDirty);
            var invalid = Rules.Count(r => !r.IsValid);
            if (invalid > 0)
            {
                return $"{invalid} regla(s) con errores";
            }

            return dirty == 0 ? "Sin cambios" : $"{dirty} regla(s) modificada(s) sin guardar";
        }
    }

    /// <summary>Error de carga, o nulo.</summary>
    public string? LoadError
    {
        get => _loadError;
        private set => SetProperty(ref _loadError, value);
    }

    /// <summary>Carga la configuración resuelta de la organización activa.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea.</returns>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        LoadError = null;
        try
        {
            var config = await _naming.GetConfigAsync(null, ct).ConfigureAwait(true);
            Apply(config);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"NamingSchemeSettingsViewModel.LoadAsync: {ex}");
            LoadError = "No se pudo cargar el esquema de nombres.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Guarda las reglas modificadas en el ámbito de la organización activa (una entrada de Actividad por lote).</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    public async Task<CommandResult> SaveAsync(CancellationToken ct = default)
    {
        if (Rules.FirstOrDefault(r => !r.IsValid) is { } invalid)
        {
            return CommandResult.Fail(CommandErrorCode.InvalidInput, $"{invalid.DisplayName}: {invalid.Error}");
        }

        var dirty = Rules.Where(r => r.IsDirty).Select(r => r.Rule with { OrganizationId = _organizationId }).ToList();
        if (dirty.Count == 0)
        {
            return CommandResult.Ok();
        }

        IsBusy = true;
        try
        {
            if (_naming is RackPulse.Data.Naming.SqliteNamingSchemeService sqlite)
            {
                var saved = await sqlite.SaveConfigAsync(new NamingSchemeConfigDto(_organizationId, dirty), ct).ConfigureAwait(true);
                if (saved.Failed || saved.Value is null)
                {
                    return saved;
                }

                Apply(saved.Value);
                return CommandResult.Ok();
            }

            foreach (var rule in dirty)
            {
                var result = await _naming.SaveRuleAsync(rule, ct).ConfigureAwait(true);
                if (result.Failed)
                {
                    return result;
                }
            }

            Apply(await _naming.GetConfigAsync(_organizationId, ct).ConfigureAwait(true));
            return CommandResult.Ok();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"NamingSchemeSettingsViewModel.SaveAsync: {ex}");
            return CommandResult.Fail(CommandErrorCode.Unexpected, "No se pudo guardar el esquema de nombres.");
        }
        finally
        {
            IsBusy = false;
            RefreshState();
        }
    }

    /// <summary>Restablece los valores por defecto del ámbito actual y recarga.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    public async Task<CommandResult> ResetAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            var result = await _naming.ResetToDefaultsAsync(_organizationId, ct).ConfigureAwait(true);
            if (result.Succeeded)
            {
                Apply(await _naming.GetConfigAsync(_organizationId, ct).ConfigureAwait(true));
            }

            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"NamingSchemeSettingsViewModel.ResetAsync: {ex}");
            return CommandResult.Fail(CommandErrorCode.Unexpected, "No se pudo restablecer el esquema de nombres.");
        }
        finally
        {
            IsBusy = false;
            RefreshState();
        }
    }

    /// <summary>Descarta los cambios locales (vuelve a leer).</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea.</returns>
    public Task DiscardAsync(CancellationToken ct = default) => LoadAsync(ct);

    private void Apply(NamingSchemeConfigDto config)
    {
        foreach (var row in Rules)
        {
            row.Edited -= Row_Edited;
        }

        Rules.Clear();
        OrganizationId = config.OrganizationId;
        foreach (var rule in config.Rules)
        {
            var row = new NamingRuleRowViewModel(rule);
            row.Edited += Row_Edited;
            Rules.Add(row);
        }

        OnPropertyChanged(nameof(ScopeText));
        RefreshState();
    }

    private void Row_Edited(object? sender, EventArgs e) => RefreshState();

    private void RefreshState()
    {
        HasChanges = Rules.Any(r => r.IsDirty);
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanReset));
        OnPropertyChanged(nameof(ChangesText));
    }
}
