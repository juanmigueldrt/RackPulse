using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.ViewModels.Activity;

/// <summary>Fila de la tabla de auditoría (D21) con los textos ya formateados.</summary>
public sealed class ActivityRowItem
{
    public ActivityRowItem(ActivityEntryDto entry)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
    }

    public ActivityEntryDto Entry { get; }

    /// <summary>Fecha y hora local, «28/11/2026 09:42».</summary>
    public string AtText => Entry.At.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

    public string SeverityText => ActivityViewModel.SeverityText(Entry.Severity);

    public bool IsInfo => Entry.Severity == ActivitySeverity.Info;

    public bool IsWarning => Entry.Severity == ActivitySeverity.Warning;

    public bool IsError => Entry.Severity == ActivitySeverity.Error;

    public string CategoryText => ActivityViewModel.CategoryText(Entry.Category);

    public string UserName => Entry.UserName;

    public string Message => Entry.Message;

    public string TargetText => string.IsNullOrWhiteSpace(Entry.Target) ? "—" : Entry.Target!;
}

/// <summary>
/// ViewModel de «Actividad / Logs» (ORC-189, D21): filtros combinables (texto, severidad, categoría y rango
/// temporal) sobre <see cref="IActivityLogService.QueryAsync"/> con paginación en el servicio.
/// </summary>
public sealed partial class ActivityViewModel : ObservableObject
{
    private static readonly ActivityCategory[] CategoryOrder =
    {
        ActivityCategory.Rack, ActivityCategory.Cable, ActivityCategory.Network,
        ActivityCategory.User, ActivityCategory.Settings, ActivityCategory.Billing,
    };

    private static readonly TimeSpan?[] TimeRanges = { null, TimeSpan.FromHours(24), TimeSpan.FromDays(7), TimeSpan.FromDays(30) };

    private static readonly int[] PageSizes = { 25, 50, 100 };

    private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(250);

    private readonly IActivityLogService _activityService;

    private string _searchText = string.Empty;
    private bool _infoOn;
    private bool _warningOn;
    private bool _errorOn;
    private int _categoryIndex;
    private int _timeRangeIndex;
    private int _pageSizeIndex;
    private int _page = 1;
    private int _total;
    private IReadOnlyList<ActivityRowItem> _entries = Array.Empty<ActivityRowItem>();
    private bool _isLoading;
    private bool _hasLoaded;
    private string? _errorMessage;
    private int _queryVersion;
    private CancellationTokenSource? _debounce;
    private bool _suspendQuery;

    public ActivityViewModel(IActivityLogService activityService)
    {
        _activityService = activityService ?? throw new ArgumentNullException(nameof(activityService));
        CategoryOptions = new[] { "Todas" }.Concat(CategoryOrder.Select(CategoryText)).ToArray();
    }

    // ---- Opciones de los selectores ----

    /// <summary>«Todas», Rack, Cableado, Red, Usuarios, Configuración, Pagos.</summary>
    public IReadOnlyList<string> CategoryOptions { get; }

    public IReadOnlyList<string> TimeRangeOptions { get; } = new[] { "Todo", "Últimas 24 h", "Últimos 7 días", "Últimos 30 días" };

    public IReadOnlyList<string> PageSizeOptions { get; } = PageSizes.Select(s => s.ToString(CultureInfo.CurrentCulture)).ToArray();

    // ---- Filtros ----

    /// <summary>Texto libre en mensaje, usuario y objetivo (con espera corta al teclear).</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                OnFiltersChanged(debounce: true);
            }
        }
    }

    public bool IsInfoOn
    {
        get => _infoOn;
        set
        {
            if (SetProperty(ref _infoOn, value))
            {
                OnFiltersChanged();
            }
        }
    }

    public bool IsWarningOn
    {
        get => _warningOn;
        set
        {
            if (SetProperty(ref _warningOn, value))
            {
                OnFiltersChanged();
            }
        }
    }

    public bool IsErrorOn
    {
        get => _errorOn;
        set
        {
            if (SetProperty(ref _errorOn, value))
            {
                OnFiltersChanged();
            }
        }
    }

    /// <summary>Índice en <see cref="CategoryOptions"/> (0 = todas).</summary>
    public int CategoryIndex
    {
        get => _categoryIndex;
        set
        {
            if (SetProperty(ref _categoryIndex, Math.Clamp(value, 0, CategoryOrder.Length)))
            {
                OnFiltersChanged();
            }
        }
    }

    /// <summary>Índice en <see cref="TimeRangeOptions"/> (0 = todo).</summary>
    public int TimeRangeIndex
    {
        get => _timeRangeIndex;
        set
        {
            if (SetProperty(ref _timeRangeIndex, Math.Clamp(value, 0, TimeRanges.Length - 1)))
            {
                OnFiltersChanged();
            }
        }
    }

    /// <summary>Índice en <see cref="PageSizeOptions"/>.</summary>
    public int PageSizeIndex
    {
        get => _pageSizeIndex;
        set
        {
            if (SetProperty(ref _pageSizeIndex, Math.Clamp(value, 0, PageSizes.Length - 1)))
            {
                _page = 1;
                _ = QueryAsync();
            }
        }
    }

    public bool HasActiveFilters =>
        _searchText.Trim().Length > 0 || _infoOn || _warningOn || _errorOn || _categoryIndex > 0 || _timeRangeIndex > 0;

    // ---- Resultados y paginación ----

    public IReadOnlyList<ActivityRowItem> Entries
    {
        get => _entries;
        private set => SetProperty(ref _entries, value);
    }

    public int PageSize => PageSizes[_pageSizeIndex];

    public int CurrentPage => _page;

    public int PageCount => Math.Max(1, (int)Math.Ceiling(_total / (double)PageSize));

    public int Total => _total;

    public string PageText => string.Create(CultureInfo.CurrentCulture, $"Página {_page} de {PageCount}");

    /// <summary>«1–25 de 214 eventos».</summary>
    public string RangeText
    {
        get
        {
            var noun = _total == 1 ? "evento" : "eventos";
            if (_total == 0)
            {
                return $"0 {noun}";
            }

            var first = ((_page - 1) * PageSize) + 1;
            var last = first + _entries.Count - 1;
            return string.Create(CultureInfo.CurrentCulture, $"{first}–{last} de {_total} {noun}");
        }
    }

    /// <summary>Total de eventos que cumplen el filtro (tarjeta de cabecera).</summary>
    public string TotalCountText => _total.ToString(CultureInfo.CurrentCulture);

    /// <summary>Contador total para la cabecera.</summary>
    public string TotalText => string.Create(CultureInfo.CurrentCulture, $"{_total} {(_total == 1 ? "evento" : "eventos")}");

    public bool CanGoPrevious => _page > 1 && !_isLoading;

    public bool CanGoNext => _page < PageCount && !_isLoading;

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                RaiseResultsChanged();
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError
    {
        get => _errorMessage is not null;
        set
        {
            if (!value)
            {
                ErrorMessage = null;
            }
        }
    }

    public bool IsEmpty => _hasLoaded && !_isLoading && _entries.Count == 0;

    public string EmptyText => HasActiveFilters
        ? "Ningún evento coincide con los filtros"
        : "Todavía no hay actividad registrada";

    // ---- Formato ----

    public static string SeverityText(ActivitySeverity severity) => severity switch
    {
        ActivitySeverity.Info => "Info",
        ActivitySeverity.Warning => "Warning",
        ActivitySeverity.Error => "Error",
        _ => severity.ToString(),
    };

    public static string CategoryText(ActivityCategory category) => category switch
    {
        ActivityCategory.Rack => "Rack",
        ActivityCategory.Cable => "Cableado",
        ActivityCategory.Network => "Red",
        ActivityCategory.User => "Usuarios",
        ActivityCategory.Settings => "Configuración",
        ActivityCategory.Billing => "Pagos",
        _ => category.ToString(),
    };

    // ---- Comandos ----

    [RelayCommand]
    private Task LoadAsync()
    {
        _page = 1;
        return QueryAsync();
    }

    [RelayCommand]
    private void ToggleInfo() => IsInfoOn = !IsInfoOn;

    [RelayCommand]
    private void ToggleWarning() => IsWarningOn = !IsWarningOn;

    [RelayCommand]
    private void ToggleError() => IsErrorOn = !IsErrorOn;

    [RelayCommand]
    private async Task PreviousPageAsync()
    {
        if (_page > 1)
        {
            _page--;
            await QueryAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task NextPageAsync()
    {
        if (_page < PageCount)
        {
            _page++;
            await QueryAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Vuelve a todos los filtros por defecto y consulta una sola vez.</summary>
    [RelayCommand]
    private Task ClearFiltersAsync()
    {
        _suspendQuery = true;
        try
        {
            SearchText = string.Empty;
            IsInfoOn = false;
            IsWarningOn = false;
            IsErrorOn = false;
            CategoryIndex = 0;
            TimeRangeIndex = 0;
        }
        finally
        {
            _suspendQuery = false;
        }

        CancelDebounce();
        OnPropertyChanged(nameof(HasActiveFilters));
        _page = 1;
        return QueryAsync();
    }

    /// <summary>Construye el filtro del contrato a partir del estado de la barra.</summary>
    public ActivityFilterDto BuildFilter()
    {
        HashSet<ActivitySeverity>? severities = null;
        if (_infoOn || _warningOn || _errorOn)
        {
            severities = new HashSet<ActivitySeverity>();
            if (_infoOn)
            {
                severities.Add(ActivitySeverity.Info);
            }

            if (_warningOn)
            {
                severities.Add(ActivitySeverity.Warning);
            }

            if (_errorOn)
            {
                severities.Add(ActivitySeverity.Error);
            }
        }

        var categories = _categoryIndex > 0
            ? new HashSet<ActivityCategory> { CategoryOrder[_categoryIndex - 1] }
            : null;

        var span = TimeRanges[_timeRangeIndex];
        DateTimeOffset? from = span is { } s ? DateTimeOffset.Now - s : null;
        var text = _searchText.Trim();

        return new ActivityFilterDto(
            From: from,
            Severities: severities,
            Categories: categories,
            Text: text.Length == 0 ? null : text);
    }

    private void OnFiltersChanged(bool debounce = false)
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(EmptyText));
        if (_suspendQuery)
        {
            return;
        }

        _page = 1;
        CancelDebounce();
        if (!debounce)
        {
            _ = QueryAsync();
            return;
        }

        var cts = new CancellationTokenSource();
        _debounce = cts;
        _ = DebouncedQueryAsync(cts.Token);
    }

    private async Task DebouncedQueryAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(SearchDebounce, token).ConfigureAwait(true);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        if (!token.IsCancellationRequested)
        {
            await QueryAsync().ConfigureAwait(true);
        }
    }

    private void CancelDebounce()
    {
        _debounce?.Cancel();
        _debounce?.Dispose();
        _debounce = null;
    }

    private async Task QueryAsync()
    {
        var version = ++_queryVersion;
        IsLoading = true;
        try
        {
            var filter = BuildFilter();
            var result = await _activityService.QueryAsync(filter, _page, PageSize).ConfigureAwait(true);
            if (version != _queryVersion)
            {
                return;
            }

            // Si el total ha bajado y la página ya no existe, vuelve a la última.
            var lastPage = Math.Max(1, (int)Math.Ceiling(result.Total / (double)PageSize));
            if (result.Items.Count == 0 && result.Total > 0 && _page > lastPage)
            {
                _page = lastPage;
                result = await _activityService.QueryAsync(filter, _page, PageSize).ConfigureAwait(true);
                if (version != _queryVersion)
                {
                    return;
                }
            }

            _total = result.Total;
            Entries = result.Items.Select(e => new ActivityRowItem(e)).ToList();
            ErrorMessage = null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            if (version == _queryVersion)
            {
                _hasLoaded = true;
                IsLoading = false;
                RaiseResultsChanged();
            }
        }
    }

    private void RaiseResultsChanged()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(TotalCountText));
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(PageCount));
        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(RangeText));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
        PreviousPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
    }
}
