using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using RackPulse.App.Services;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.ViewModels;

/// <summary>Elemento de presentación de una tarjeta de rack: texto y proporciones ya calculados.</summary>
public sealed class RackCardItem
{
    public RackCardItem(RackSummaryDto rack)
    {
        Rack = rack;
        var total = Math.Max(rack.TotalPorts, 0);
        var ratio = total == 0 ? 0d : Math.Clamp((double)rack.UsedPorts / total, 0d, 1d);
        OccupancyPercent = string.Create(CultureInfo.CurrentCulture, $"{Math.Round(ratio * 100):0}%");
        FillWidth = new GridLength(ratio, GridUnitType.Star);
        RemainWidth = new GridLength(1d - ratio, GridUnitType.Star);
        HeightText = $"{rack.HeightU}U";
        DevicesText = rack.DeviceCount == 1 ? "1 equipo" : $"{rack.DeviceCount} equipos";
        PortsText = $"{rack.UsedPorts} / {rack.TotalPorts} puertos";
    }

    public RackSummaryDto Rack { get; }
    public string Name => Rack.Name;
    public string Location => Rack.Location;
    public string HeightText { get; }
    public string DevicesText { get; }
    public string PortsText { get; }
    public string OccupancyPercent { get; }
    public GridLength FillWidth { get; }
    public GridLength RemainWidth { get; }
}

public sealed partial class RacksViewModel : ObservableObject
{
    private readonly IRackQueryService _racksService;
    private readonly INavigationService _navigation;
    private bool _isLoading;
    private bool _hasLoaded;
    private int _loadVersion;

    public RacksViewModel(IRackQueryService racksService, INavigationService navigation)
    {
        _racksService = racksService;
        _navigation = navigation;
    }

    /// <summary>Racks mostrados en la rejilla.</summary>
    public ObservableCollection<RackCardItem> Racks { get; } = new();

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>Verdadero cuando la carga terminó y no hay racks.</summary>
    public bool IsEmpty => _hasLoaded && !_isLoading && Racks.Count == 0;

    /// <summary>Texto del contador de racks.</summary>
    public string CountText => Racks.Count == 1 ? "1 rack" : $"{Racks.Count} racks";

    [RelayCommand]
    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            var racks = await _racksService.GetRacksAsync().ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            Racks.Clear();
            foreach (var rack in racks)
            {
                Racks.Add(new RackCardItem(rack));
            }
        }
        finally
        {
            if (version == _loadVersion)
            {
                _hasLoaded = true;
                IsLoading = false;
                OnPropertyChanged(nameof(CountText));
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    [RelayCommand]
    private void OpenRack(RackSummaryDto? rack)
    {
        if (rack is not null)
        {
            _navigation.NavigateTo(PageKeys.RackDetail, rack.Id);
        }
    }
}
