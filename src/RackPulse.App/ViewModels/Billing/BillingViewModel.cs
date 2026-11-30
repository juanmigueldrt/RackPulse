using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Core.Collections;

namespace RackPulse.App.ViewModels.Billing;

/// <summary>Textos compartidos de planes y estados.</summary>
public static class BillingText
{
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    public static string Plan(SubscriptionPlan plan) => plan switch
    {
        SubscriptionPlan.Basic => "Básico",
        SubscriptionPlan.Pro => "Profesional",
        SubscriptionPlan.Support24x7 => "Soporte 24x7",
        _ => plan.ToString(),
    };

    public static string Status(SubscriptionStatus status) => status switch
    {
        SubscriptionStatus.Active => "Activa",
        SubscriptionStatus.Trial => "Prueba",
        SubscriptionStatus.PastDue => "Pago vencido",
        SubscriptionStatus.Cancelled => "Cancelada",
        _ => status.ToString(),
    };

    public static string Money(decimal amount) => amount.ToString("#,##0.00 €", Es);

    public static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}

/// <summary>Tarjeta de plan (D30 / L30).</summary>
public sealed class PlanItem
{
    public PlanItem(PlanDto plan)
    {
        Plan = plan;
        PriceText = BillingText.Money(plan.MonthlyPrice);
        IsFeatured = plan.Plan == SubscriptionPlan.Support24x7;
    }

    public PlanDto Plan { get; }
    public string Name => Plan.Name;
    public string PriceText { get; }
    public string SlaBadge => Plan.SlaBadge;
    public bool HasSlaBadge => !string.IsNullOrWhiteSpace(Plan.SlaBadge);
    public IReadOnlyList<string> Features => Plan.Features;

    /// <summary>El plan Soporte 24x7 se destaca con borde de acento.</summary>
    public bool IsFeatured { get; }
    public bool IsRegular => !IsFeatured;
}

/// <summary>Indicadores de estado de una suscripción para elegir la píldora en XAML.</summary>
public class SubscriptionStatusFlags
{
    protected SubscriptionStatusFlags(SubscriptionStatus status)
    {
        StatusValue = status;
        StatusText = BillingText.Status(status);
    }

    public SubscriptionStatus StatusValue { get; }
    public string StatusText { get; }
    public bool IsActiveStatus => StatusValue == SubscriptionStatus.Active;
    public bool IsTrialStatus => StatusValue == SubscriptionStatus.Trial;
    public bool IsPastDueStatus => StatusValue == SubscriptionStatus.PastDue;
    public bool IsCancelledStatus => StatusValue == SubscriptionStatus.Cancelled;
}

/// <summary>Suscripción en la ficha de cliente.</summary>
public sealed class SubscriptionItem : SubscriptionStatusFlags
{
    public SubscriptionItem(SubscriptionDto subscription)
        : base(subscription.Status)
    {
        Subscription = subscription;
        PlanText = BillingText.Plan(subscription.Plan);
        RenewsText = "Renueva " + BillingText.Date(subscription.Renews);
        CoverageText = subscription.Support24x7Included ? "Cobertura 24x7" : "Horario laboral";
    }

    public SubscriptionDto Subscription { get; }
    public string PlanText { get; }
    public string RenewsText { get; }
    public string CoverageText { get; }
    public bool Has24x7 => Subscription.Support24x7Included;
}

/// <summary>Fila de la tabla de clientes / suscripciones (D30 / L30).</summary>
public sealed class CustomerRowItem : SubscriptionStatusFlags
{
    public CustomerRowItem(CustomerDto customer, SubscriptionDto? primary)
        : base(primary?.Status ?? SubscriptionStatus.Cancelled)
    {
        Customer = customer;
        Primary = primary;
        PlanText = primary is null ? "Sin suscripción" : BillingText.Plan(primary.Plan);
        RenewsText = primary is null ? "—" : BillingText.Date(primary.Renews);
        Has24x7 = customer.Subscriptions.Any(s => s.Support24x7Included && s.Status != SubscriptionStatus.Cancelled);
        CoverageText = Has24x7 ? "24x7" : "Laboral";
        var site = (customer.SiteLocation ?? string.Empty).Trim();
        var firstLine = site.Split('\n', 2)[0].Trim().TrimStart('•', '-', ' ');
        SiteText = firstLine.Length == 0 ? "—" : firstLine;
        HasSpecialCare = !string.IsNullOrWhiteSpace(customer.SpecialCareNotes);
    }

    public CustomerDto Customer { get; }
    public SubscriptionDto? Primary { get; }
    public string Name => Customer.Name;
    public string PlanText { get; }
    public string RenewsText { get; }
    public bool Has24x7 { get; }
    public bool HasNo24x7 => !Has24x7;
    public string CoverageText { get; }
    public string SiteText { get; }
    public bool HasSpecialCare { get; }
}

/// <summary>Factura del historial (D31 / L31).</summary>
public sealed class InvoiceItem
{
    public InvoiceItem(InvoiceDto invoice)
    {
        Invoice = invoice;
        AmountText = BillingText.Money(invoice.Amount);
        DateText = BillingText.Date(invoice.IssuedOn);
        var status = invoice.Status ?? string.Empty;
        IsPaid = status.StartsWith("Pagad", StringComparison.CurrentCultureIgnoreCase);
        IsOverdue = status.StartsWith("Vencid", StringComparison.CurrentCultureIgnoreCase);
        IsPending = !IsPaid && !IsOverdue;
    }

    public InvoiceDto Invoice { get; }
    public string Number => Invoice.Number;
    public string Status => Invoice.Status;
    public string AmountText { get; }
    public string DateText { get; }
    public bool IsPaid { get; }
    public bool IsOverdue { get; }
    public bool IsPending { get; }
}

/// <summary>Cabecera de la ficha de cliente (D31 / L31).</summary>
public sealed class CustomerDetailItem
{
    public CustomerDetailItem(CustomerDto customer, IReadOnlyDictionary<SubscriptionPlan, PlanDto> plans)
    {
        Customer = customer;
        var primary = BillingViewModel.PrimaryOf(customer);
        if (primary is null)
        {
            PlanSummary = "Sin suscripción activa";
        }
        else
        {
            var name = plans.TryGetValue(primary.Plan, out var plan) ? plan.Name : BillingText.Plan(primary.Plan);
            PlanSummary = plan is null ? name : $"{name} · {BillingText.Money(plan.MonthlyPrice)}/mes";
        }

        Has24x7 = customer.Subscriptions.Any(s => s.Support24x7Included && s.Status is SubscriptionStatus.Active or SubscriptionStatus.Trial);
        Initials = string.Concat(customer.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => w[..1]))
            .ToUpper(CultureInfo.CurrentCulture);
    }

    public CustomerDto Customer { get; }
    public string Name => Customer.Name;
    public string Initials { get; }
    public string ContactName => Customer.ContactName;
    public string Email => Customer.Email;
    public string Phone => Customer.Phone;
    public string TaxIdMasked => Customer.TaxIdMasked;
    public string PlanSummary { get; }
    public bool Has24x7 { get; }
}

/// <summary>Pagos y suscripciones 24x7: maqueta Fase 1 sin pasarela ni datos de tarjeta (D30, D31).</summary>
public sealed partial class BillingViewModel : ObservableObject
{
    /// <summary>Opciones del filtro de estado; el índice 0 es «Todos».</summary>
    public static readonly IReadOnlyList<string> StatusFilters = new[]
    {
        "Todos los estados",
        BillingText.Status(SubscriptionStatus.Active),
        BillingText.Status(SubscriptionStatus.Trial),
        BillingText.Status(SubscriptionStatus.PastDue),
        BillingText.Status(SubscriptionStatus.Cancelled),
    };

    private static readonly SubscriptionStatus[] FilterStatuses =
    {
        SubscriptionStatus.Active, SubscriptionStatus.Trial, SubscriptionStatus.PastDue, SubscriptionStatus.Cancelled,
    };

    private readonly IBillingService _billing;
    private readonly List<CustomerDto> _customers = new();
    private Dictionary<CustomerDto, CustomerRowItem> _customerRows = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SubscriptionPlan, PlanDto> _plans = new();
    private int _loadVersion;
    private int _detailVersion;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private int _statusFilterIndex;

    [ObservableProperty]
    private string _mrrText = BillingText.Money(0);

    [ObservableProperty]
    private string _clients24x7Text = "0";

    [ObservableProperty]
    private string _renewalsText = "0";

    [ObservableProperty]
    private CustomerDetailItem? _detail;

    [ObservableProperty]
    private bool _isPanelOpen;

    [ObservableProperty]
    private bool _isDetailLoading;

    [ObservableProperty]
    private string _notesDraft = string.Empty;

    [ObservableProperty]
    private string _siteLocationDraft = string.Empty;

    [ObservableProperty]
    private string _notesMessage = string.Empty;

    public BillingViewModel(IBillingService billing)
    {
        _billing = billing;
    }

    public ObservableCollection<PlanItem> Plans { get; } = new();

    public ObservableCollection<CustomerRowItem> Customers { get; } = new();

    public ObservableCollection<SubscriptionItem> DetailSubscriptions { get; } = new();

    public ObservableCollection<InvoiceItem> Invoices { get; } = new();

    public IReadOnlyList<string> StatusFilterOptions => StatusFilters;

    public string FooterText => $"{Customers.Count} de {_customers.Count} clientes";

    public bool IsEmpty => !IsLoading && Customers.Count == 0;

    public bool HasNotesMessage => NotesMessage.Length > 0;

    public bool HasNoInvoices => !IsDetailLoading && Invoices.Count == 0;

    /// <summary>Hay cambios sin guardar en las notas.</summary>
    public bool CanSaveNotes => Detail is not null
        && (!string.Equals(NotesDraft, Detail.Customer.SpecialCareNotes, StringComparison.Ordinal)
            || !string.Equals(SiteLocationDraft, Detail.Customer.SiteLocation, StringComparison.Ordinal));

    /// <summary>Suscripción principal: la 24x7 vigente si existe, si no la primera no cancelada.</summary>
    public static SubscriptionDto? PrimaryOf(CustomerDto customer) =>
        customer.Subscriptions
            .OrderBy(s => s.Status == SubscriptionStatus.Cancelled ? 1 : 0)
            .ThenByDescending(s => s.Support24x7Included)
            .ThenByDescending(s => s.Plan)
            .FirstOrDefault();

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnStatusFilterIndexChanged(int value) => ApplyFilter();

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));

    partial void OnIsDetailLoadingChanged(bool value) => OnPropertyChanged(nameof(HasNoInvoices));

    partial void OnNotesMessageChanged(string value) => OnPropertyChanged(nameof(HasNotesMessage));

    partial void OnDetailChanged(CustomerDetailItem? value) => OnPropertyChanged(nameof(CanSaveNotes));

    partial void OnNotesDraftChanged(string value) => OnPropertyChanged(nameof(CanSaveNotes));

    partial void OnSiteLocationDraftChanged(string value) => OnPropertyChanged(nameof(CanSaveNotes));

    [RelayCommand]
    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            var plansTask = _billing.GetPlansAsync();
            var customersTask = _billing.GetCustomersAsync();
            await Task.WhenAll(plansTask, customersTask).ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            _plans.Clear();
            Plans.Clear();
            foreach (var plan in plansTask.Result.OrderBy(p => p.Plan))
            {
                _plans[plan.Plan] = plan;
                Plans.Add(new PlanItem(plan));
            }

            _customers.Clear();
            _customers.AddRange(customersTask.Result.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase));
            UpdateKpis();
            ApplyFilter();
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
            }
        }
    }

    [RelayCommand]
    private async Task SelectCustomerAsync(CustomerRowItem? row)
    {
        if (row is null)
        {
            return;
        }

        var version = ++_detailVersion;
        IsPanelOpen = true;
        IsDetailLoading = true;
        NotesMessage = string.Empty;
        try
        {
            var customerTask = _billing.GetCustomerAsync(row.Customer.Id);
            var invoicesTask = _billing.GetInvoicesAsync(row.Customer.Id);
            await Task.WhenAll(customerTask, invoicesTask).ConfigureAwait(true);
            if (version != _detailVersion)
            {
                return;
            }

            ShowDetail(customerTask.Result ?? row.Customer, invoicesTask.Result);
        }
        finally
        {
            if (version == _detailVersion)
            {
                IsDetailLoading = false;
            }
        }
    }

    [RelayCommand]
    private void ClosePanel()
    {
        ++_detailVersion;
        IsPanelOpen = false;
        Detail = null;
        DetailSubscriptions.Clear();
        Invoices.Clear();
        OnPropertyChanged(nameof(HasNoInvoices));
    }

    [RelayCommand]
    private void RevertNotes()
    {
        if (Detail is not null)
        {
            NotesDraft = Detail.Customer.SpecialCareNotes;
            SiteLocationDraft = Detail.Customer.SiteLocation;
            NotesMessage = string.Empty;
        }
    }

    [RelayCommand]
    private async Task SaveNotesAsync()
    {
        if (Detail is null)
        {
            return;
        }

        var updated = await _billing
            .UpdateCustomerNotesAsync(Detail.Customer.Id, NotesDraft.Trim(), SiteLocationDraft.Trim())
            .ConfigureAwait(true);

        var index = _customers.FindIndex(c => c.Id == updated.Id);
        if (index >= 0)
        {
            _customers[index] = updated;
        }

        Detail = new CustomerDetailItem(updated, _plans);
        NotesDraft = updated.SpecialCareNotes;
        SiteLocationDraft = updated.SiteLocation;
        NotesMessage = "Notas guardadas.";
        ApplyFilter();
    }

    private void ShowDetail(CustomerDto customer, IReadOnlyList<InvoiceDto> invoices)
    {
        Detail = new CustomerDetailItem(customer, _plans);
        NotesDraft = customer.SpecialCareNotes;
        SiteLocationDraft = customer.SiteLocation;

        DetailSubscriptions.Clear();
        foreach (var s in customer.Subscriptions.OrderBy(s => s.Status).ThenBy(s => s.Renews))
        {
            DetailSubscriptions.Add(new SubscriptionItem(s));
        }

        Invoices.Clear();
        foreach (var invoice in invoices.OrderByDescending(i => i.IssuedOn))
        {
            Invoices.Add(new InvoiceItem(invoice));
        }

        OnPropertyChanged(nameof(HasNoInvoices));
    }

    private void UpdateKpis()
    {
        decimal mrr = 0;
        var clients24x7 = 0;
        var renewals = 0;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var horizon = today.AddDays(30);

        foreach (var customer in _customers)
        {
            var billable = customer.Subscriptions
                .Where(s => s.Status is SubscriptionStatus.Active or SubscriptionStatus.PastDue)
                .ToList();
            mrr += billable.Sum(s => _plans.TryGetValue(s.Plan, out var plan) ? plan.MonthlyPrice : 0m);

            if (customer.Subscriptions.Any(s => s.Support24x7Included && s.Status is SubscriptionStatus.Active or SubscriptionStatus.Trial))
            {
                clients24x7++;
            }

            renewals += customer.Subscriptions.Count(s =>
                s.Status != SubscriptionStatus.Cancelled && s.Renews >= today && s.Renews <= horizon);
        }

        MrrText = BillingText.Money(mrr);
        Clients24x7Text = clients24x7.ToString(CultureInfo.CurrentCulture);
        RenewalsText = renewals.ToString(CultureInfo.CurrentCulture);
    }

    private void ApplyFilter()
    {
        var text = SearchText.Trim();
        SubscriptionStatus? status = StatusFilterIndex > 0 && StatusFilterIndex <= FilterStatuses.Length
            ? FilterStatuses[StatusFilterIndex - 1]
            : null;

        // OPT-B2 · B5: una fila por cliente (misma instancia mientras el DTO no cambie) + sincronización incremental.
        // La caché se recalcula en cada pasada solo con los clientes actuales (los sustituidos o borrados se descartan).
        var rows = new Dictionary<CustomerDto, CustomerRowItem>(ReferenceEqualityComparer.Instance);
        var visible = new List<CustomerRowItem>();
        foreach (var customer in _customers)
        {
            var row = _customerRows.TryGetValue(customer, out var cached) ? cached : new CustomerRowItem(customer, PrimaryOf(customer));
            rows[customer] = row;

            if (status is { } st && !customer.Subscriptions.Any(s => s.Status == st))
            {
                continue;
            }

            if (text.Length > 0
                && !customer.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                && !customer.Email.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                && !customer.SiteLocation.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            {
                continue;
            }

            visible.Add(row);
        }

        _customerRows = rows;
        ObservableCollectionSync.Sync(Customers, visible);

        OnPropertyChanged(nameof(FooterText));
        OnPropertyChanged(nameof(IsEmpty));
    }
}
