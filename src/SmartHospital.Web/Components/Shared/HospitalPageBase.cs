using Microsoft.AspNetCore.Components;
using SmartHospital.Application.Common;
using SmartHospital.Application.Network;
using SmartHospital.Domain.Network;

namespace SmartHospital.Web.Components.Shared;

/// <summary>Base for staff pages that work on one hospital at a time.</summary>
public abstract class HospitalPageBase : LiveComponentBase
{
    [Inject] protected HospitalService Hospitals { get; set; } = default!;

    public IReadOnlyList<Hospital> MyHospitals { get; private set; } = [];
    public Hospital? Hospital { get; private set; }
    public bool Ready { get; private set; }

    protected int HospitalId => Hospital!.Id;

    /// <summary>Staff roles that may use the page.</summary>
    protected abstract string[] StaffRoles { get; }

    /// <summary>Realtime events that should reload the page; empty means none.</summary>
    protected virtual RealtimeEventType[] LiveEvents => [];

    protected abstract Task LoadAsync();

    protected override async Task OnInitializedAsync()
    {
        MyHospitals = await Hospitals.ListMineAsync(StaffRoles);
        if (MyHospitals.Count > 0) await SelectAsync(MyHospitals[0].Id);
        Ready = true;
    }

    public async Task SelectAsync(int hospitalId)
    {
        StopListening();
        Hospital = MyHospitals.First(h => h.Id == hospitalId);
        await LoadAsync();
        if (LiveEvents.Length > 0) Listen(Topics.Hospital(hospitalId), LoadAsync, LiveEvents);
        StateHasChanged();
    }

    public async Task RefreshHospitalAsync()
    {
        var current = Hospital?.Id;
        MyHospitals = await Hospitals.ListMineAsync(StaffRoles);
        Hospital = MyHospitals.FirstOrDefault(h => h.Id == current);
    }
}
