using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace RackPulse.App.Views.Sites;

// P3 · ORC-224 · Paleta de dispositivos (clic y arrastrar-soltar).
public sealed partial class FloorPlanEditorPage
{
    // ===================== P3 · ORC-224: paleta de dispositivos =====================

    /// <summary>Sale del modo colocación (capa y selección de la paleta) sin reentrar en <see cref="ApplyTool"/>.</summary>
    private void ExitPlacementMode()
    {
        if (_placement.Item is null && DevicePalette.SelectedItem is null)
        {
            return;
        }

        _syncingPalette = true;
        try
        {
            _placement.Item = null;
            DevicePalette.ClearSelection();
        }
        finally
        {
            _syncingPalette = false;
        }

        UpdateRoomSelectionTools();
    }

    /// <summary>Modo 1: clic en la paleta → el siguiente clic en el plano coloca el elemento.</summary>
    private void DevicePalette_SelectedItemChanged(object? sender, DevicePaletteItem? item)
    {
        if (_syncingPalette)
        {
            return;
        }

        if (item is null)
        {
            _placement.Item = null;
            ApplyTool(ViewModel.Tool);
            return;
        }

        _cables.Tool.Cancel();
        if (_calibration.IsActive)
        {
            _calibration.Cancel();
        }

        StopRoomTools();
        SetHandMode(false);
        _cables.Tool.IsActive = false;
        _racks.IsInteractive = false;
        SelectToolButton.IsChecked = false;
        CableToolButton.IsChecked = false;
        _placement.Item = item;
        UpdateRoomSelectionTools();
        ViewModel.StatusText = item.Placement == DevicePalettePlacement.RackDevice
            ? $"Colocando {item.DisplayName}: clic sobre un rack del plano (Esc cancela)"
            : $"Colocando {item.DisplayName}: clic en el plano (Esc cancela)";
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    private async void Placement_PlacementRequested(object? sender, PalettePlacementRequestedEventArgs e) =>
        await PlaceAsync(e.Item, e.Position);

    private void Placement_Canceled(object? sender, EventArgs e)
    {
        ExitPlacementMode();
        ApplyTool(ViewModel.Tool);
    }

    /// <summary>Coloca un elemento en un punto del plano (coordenadas de mundo) a través de los comandos reales.</summary>
    private async Task PlaceAsync(DevicePaletteItem item, PlanPoint position)
    {
        if (_placing || ViewModel.Plan is null)
        {
            return;
        }

        if (item.FurnitureKind is { } furnitureKind)
        {
            // ORC-268: el mobiliario va por su propio camino (historial + selección del elemento creado).
            _placing = true;
            try
            {
                await PlaceFurnitureAsync(furnitureKind, position);
            }
            finally
            {
                _placing = false;
                if (_placement.IsActive)
                {
                    _cables.Tool.IsActive = false;
                    _racks.IsInteractive = false;
                }
            }

            return;
        }

        var permission = item.Placement is DevicePalettePlacement.Rack or DevicePalettePlacement.RackDevice
            ? Permission.EditRacks
            : Permission.EditCabling;
        if (!await _gate.EnsureAsync(this, permission, FloorTarget(), "colocar dispositivos en esta planta"))
        {
            return;
        }

        _placing = true;
        _keepViewOnReload = true;
        ViewModel.BeginSaving(); // ORC-252: insignia «Guardando…»
        var saved = false;
        try
        {
            var result = await ViewModel.PlacePaletteItemAsync(item, position, _loadCts?.Token ?? CancellationToken.None);
            saved = result.Succeeded;
            if (result.Succeeded)
            {
                ViewModel.ClearHistory(); // ORC-238: las altas desde la paleta no se rastrean.
                ShowStructure(InfoBarSeverity.Success, $"{item.DisplayName} colocado", result.Value ?? string.Empty);
            }
            else
            {
                ShowStructure(InfoBarSeverity.Warning, $"No se pudo colocar {item.DisplayName}", result.ErrorMessage ?? "Error desconocido.");
            }
        }
        catch (OperationCanceledException)
        {
            // Página abandonada.
        }
        finally
        {
            ViewModel.EndSaving(saved);
            _keepViewOnReload = false;
            _placing = false;
            if (_placement.IsActive)
            {
                // Se sigue en modo colocación para poner varios elementos seguidos (Esc sale).
                _cables.Tool.IsActive = false;
                _racks.IsInteractive = false;
            }
        }
    }

    /// <summary>Convierte el punto del arrastre (relativo al host) a coordenadas de mundo del plano.</summary>
    private PlanPoint DragWorldPoint(DragEventArgs e)
    {
        var world = PlanCanvasHost.ScreenToWorld(e.GetPosition(PlanCanvasHost));
        return new PlanPoint(world.X, world.Y);
    }

    private static string? DragKey(DragEventArgs e) =>
        e.DataView.Properties.TryGetValue(DevicePaletteItem.DragPropertyKey, out var value) ? value as string : null;

    /// <summary>Modo 2: arrastre desde la paleta; acepta solo elementos de la paleta y muestra el fantasma.</summary>
    private void PlanCanvasHost_DragOver(object sender, DragEventArgs e)
    {
        var fromPalette = DragKey(e) is not null || e.DataView.Contains(StandardDataFormats.Text);
        if (!fromPalette || !DevicePalette.IsPlacementEnabled || ViewModel.Plan is null)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        var item = DevicePaletteItem.Find(DragKey(e));
        e.DragUIOverride.Caption = item is null
            ? "Colocar aquí"
            : item.Placement == DevicePalettePlacement.RackDevice ? $"Montar {item.DisplayName} en el rack" : $"Colocar {item.DisplayName}";
        e.DragUIOverride.IsCaptionVisible = true;
        _placement.ShowGhost(DragWorldPoint(e));
    }

    private void PlanCanvasHost_DragLeave(object sender, DragEventArgs e) => _placement.ShowGhost(null);

    private async void PlanCanvasHost_Drop(object sender, DragEventArgs e)
    {
        _placement.ShowGhost(null);
        var position = DragWorldPoint(e);
        var key = DragKey(e);
        if (key is null && e.DataView.Contains(StandardDataFormats.Text))
        {
            var deferral = e.GetDeferral();
            try
            {
                key = DevicePaletteItem.KeyFromDragText(await e.DataView.GetTextAsync());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage: arrastre no legible: {ex.Message}");
            }
            finally
            {
                deferral.Complete();
            }
        }

        if (DevicePaletteItem.Find(key) is { } item && DevicePalette.IsPlacementEnabled)
        {
            await PlaceAsync(item, position);
        }
    }
}
