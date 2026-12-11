using ACS_View.Application.DTOs;
using ACS_View.Application.Interfaces;
using ACS_View.Application.State;
using ACS_View.Domain.ValueObjects;
using ACS_View.ViewModels;
using System.Reflection;

internal static class ShellNavigationRegressionTests
{
    public static async Task Run(Action<bool, string> check)
    {
        var gate = new TabReselectionCoordinator<object>();
        var people = new object(); var houses = new object(); object? active = people;
        var runs = 0;
        check(!await gate.TryRunAsync(houses, () => active, _ => { runs++; return Task.CompletedTask; }), "Switching tabs cannot restore the newly invoked section");
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<bool>? current = null;
        var first = gate.TryRunAsync(people, () => active, async valid => { current = valid; runs++; await pending.Task; });
        check(!await gate.TryRunAsync(people, () => active, _ => Task.CompletedTask), "Repeated invocations are ignored during restoration");
        active = houses;
        check(!current!(), "Leaving a section invalidates visual work");
        gate.Invalidate(); active = people;
        check(!current(), "Leaving and returning cannot revive an old restoration");
        pending.SetResult(); await first;
        check(await gate.TryRunAsync(people, () => active, _ => Task.CompletedTask), "Gate releases after an asynchronous restoration");
        try { await gate.TryRunAsync(people, () => active, _ => throw new InvalidOperationException("synthetic")); }
        catch (InvalidOperationException) { }
        check(await gate.TryRunAsync(people, () => active, _ => Task.CompletedTask), "Gate releases after a failure");
        check(runs == 1, "Unselected and duplicate tabs perform no reset work");

        var patientRequests = new List<(string Search, int Skip, int Take, PatientListFilterDto Filter)>();
        TaskCompletionSource<PagedResultDto<PatientListItemDto>>? oldPatient = null;
        var patientService = Stub<IPatientService>((method, args) =>
        {
            if (method.Name != "GetPatientListAsync") throw new InvalidOperationException(method.Name);
            var filter = (PatientListFilterDto)args![3]!;
            patientRequests.Add(((string?)args[0] ?? "", (int)args[1]!, (int)args[2]!, filter));
            if (filter.FilterKey == "GEST") return oldPatient!.Task;
            return Task.FromResult(new PagedResultDto<PatientListItemDto> { TotalCount = 75,
                Items = Enumerable.Range((int)args[1]! + 1, 30).Select(i => new PatientListItemDto { Id = i, Name = filter.FilterKey + " " + i }).ToArray() });
        });
        var popup = Stub<IPopupService>((method, args) => Task.FromResult(new PopupResultDto<PatientListFilterDto>
        { WasDismissed = false, Result = new PatientListFilterDto { FilterKey = "COMBINED:TEST", SortBy = PatientListSortOption.Age, SortDescending = true, MinimumAge = 12, OnlyBolsaFamilia = true, WithoutHouse = true, Sexes = ["F"] } }));
        var patients = new RegistersViewModel(null!, patientService, null!, popup, null!);
        await patients.LoadPatients();
        check(patientRequests.Count == 1 && patientRequests[0].Take == 30, "People loads only its first 30 records");
        await patients.LoadPatients();
        check(patientRequests.Count == 1, "Returning to People preserves its cached first page");
        var filterCommand = (Command)patients.Filter; filterCommand.Execute(null); await filterCommand.Execution;
        check(patients.HasActiveFilters, "Combined, sort and demographic filters are active before reset");
        patients.SearchText = "search"; patients.ScrollToId = 99;
        var textChangedLoads = 0;
        patients.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(patients.SearchText) && !patients.IsResettingTab) textChangedLoads++; };
        await patients.ResetTabAsync();
        var restored = patientRequests[^1];
        check(restored.Search == "" && restored.Filter.FilterKey == "ALL" && !restored.Filter.HasListFilters,
            "People reset clears text, combined health filters, age, sex, benefits and sort");
        check(!patients.HasActiveFilters && patients.FilterSummary == "" && patients.Condition == "Pacientes" && patients.ScrollToId == 0,
            "People reset restores labels and clears pending patient positioning");
        check(textChangedLoads == 0 && restored.Skip == 0 && restored.Take == 30, "People reset suppresses TextChanged search and restarts pagination");
        var count = patientRequests.Count; await patients.ResetTabAsync();
        check(patientRequests.Count == count, "Already restored People avoids a redundant query");
        var more = (Command)patients.LoadMorePatientsCommand; more.Execute(null); await more.Execution;
        check(patients.Patients.Count == 60, "People pagination remains incremental");
        await patients.ResetTabAsync();
        check(patients.Patients.Count == 30 && patientRequests[^1].Skip == 0, "Reselection after pagination restores the first page");
        oldPatient = new(TaskCreationOptions.RunContinuationsAsynchronously);
        patients.SetFilter("GEST"); var oldLoad = patients.LoadPatients();
        var snapshot = patientRequests[^1].Filter;
        patients.SetFilter("OTHER");
        check(snapshot.FilterKey == "GEST", "In-flight People query owns a coherent immutable filter snapshot");
        await patients.ResetTabAsync();
        oldPatient.SetResult(new PagedResultDto<PatientListItemDto> { Items = [new() { Id = 999, Name = "Stale" }], TotalCount = 1 });
        await oldLoad;
        check(patients.Patients.Count == 30 && patients.Patients.All(p => p.Id != 999), "Old People query cannot overwrite reset results");
        patients.SearchText = "delayed";
        var delayed = (Task)typeof(RegistersViewModel).GetMethod("SearchPatientsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(patients, ["delayed"])!;
        await patients.ResetTabAsync(); await delayed;
        check(patientRequests.All(r => r.Search != "delayed"), "People reset cancels the pending search debounce");

        TestListDispatcher.Pending = [];
        patients.SetFilter("OLD-QUEUED"); await patients.LoadPatients();
        await patients.ResetTabAsync();
        var callbacks = TestListDispatcher.Pending.ToArray(); TestListDispatcher.Pending = null;
        callbacks[^1](); callbacks[0]();
        check(patients.Patients.All(p => p.Name.StartsWith("ALL ")), "Queued obsolete UI callback cannot overwrite reset results");

        var houseRequests = new List<(string Search, int Skip, int Take, string Filter, HouseNumberFilterDto Numbers)>();
        TaskCompletionSource<PagedResultDto<HouseListItemDto>>? oldHouse = null;
        var houseService = Stub<IHouseService>((method, args) =>
        {
            if (method.Name != "GetHouseListAsync") throw new InvalidOperationException(method.Name);
            var filter = (string)args![3]!;
            houseRequests.Add(((string?)args[0] ?? "", (int)args[1]!, (int)args[2]!, filter, (HouseNumberFilterDto)args[4]!));
            if (filter == DashboardFilterKeys.EmptyResidences) return oldHouse!.Task;
            return Task.FromResult(new PagedResultDto<HouseListItemDto> { Items = [new() { CasaId = 1 }], TotalCount = 1 });
        });
        var housesVm = new HousesPageViewModel(houseService, null!, null!, null!);
        await housesVm.LoadInitialHousesAsync();
        housesVm.SearchText = "street"; await housesVm.LoadInitialHousesAsync();
        var clear = (Command)housesVm.ClearFiltersCommand; clear.Execute(null); await clear.Execution;
        check(houseRequests[^1].Search == "street", "Conventional Houses clear button retains its search semantics");
        oldHouse = new(TaskCreationOptions.RunContinuationsAsynchronously);
        housesVm.SetFilter(DashboardFilterKeys.EmptyResidences); var oldHousesLoad = housesVm.LoadInitialHousesAsync();
        await housesVm.ResetTabAsync();
        oldHouse.SetResult(new PagedResultDto<HouseListItemDto> { Items = [new() { CasaId = 999 }], TotalCount = 1 }); await oldHousesLoad;
        check(housesVm.SearchText == "" && !housesVm.HasActiveFilters && housesVm.FilterSummary == "" &&
            houseRequests[^1].Filter == DashboardFilterKeys.All && !houseRequests[^1].Numbers.IsActive &&
            houseRequests[^1].Skip == 0 && houseRequests[^1].Take == 30, "Houses reselection clears search and filters and restarts pagination");
        check(housesVm.Houses.Single().CasaId == 1, "Old Houses query cannot overwrite reset results");
        count = houseRequests.Count; await housesVm.ResetTabAsync();
        check(houseRequests.Count == count, "Already restored Houses avoids a redundant query");
        housesVm.SearchText = "delayed";
        delayed = (Task)typeof(HousesPageViewModel).GetMethod("SearchHousesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(housesVm, ["delayed"])!;
        await housesVm.ResetTabAsync(); await delayed;
        check(houseRequests.All(r => r.Search != "delayed"), "Houses reset cancels the pending search debounce");
        await CheckDeletionRefillsLists(check);
    }
    private static async Task CheckDeletionRefillsLists(Action<bool, string> check)
    {
        var patientIds = Enumerable.Range(1, 45).ToList();
        var houseIds = Enumerable.Range(1, 45).ToList();
        var patientService = Stub<IPatientService>((method, args) =>
        {
            switch (method.Name)
            {
                case nameof(IPatientService.DeletePatient):
                    patientIds.Remove((int)args![0]!);
                    DataChangeTracker.MarkPatientsChanged();
                    return Task.CompletedTask;
                case nameof(IPatientService.GetPatientsByHouseId):
                    return Task.FromResult<List<ACS_View.Domain.Entities.Patient>?>(null);
                case nameof(IPatientService.GetPatientListAsync):
                    return Task.FromResult(new PagedResultDto<PatientListItemDto>
                    {
                        Items = patientIds.Skip((int)args![1]!).Take((int)args[2]!)
                            .Select(id => new PatientListItemDto { Id = id }).ToArray(),
                        TotalCount = patientIds.Count
                    });
                default:
                    throw new InvalidOperationException(method.Name);
            }
        });
        var houseService = Stub<IHouseService>((method, args) =>
        {
            if (method.Name == nameof(IHouseService.DeleteHouseAsync))
            {
                houseIds.Remove((int)args![0]!);
                DataChangeTracker.MarkHousesChanged();
                return Task.CompletedTask;
            }

            return Task.FromResult(new PagedResultDto<HouseListItemDto>
            {
                Items = houseIds.Skip((int)args![1]!).Take((int)args[2]!)
                    .Select(id => new HouseListItemDto { CasaId = id }).ToArray(),
                TotalCount = houseIds.Count
            });
        });

        var patients = new RegistersViewModel(null!, patientService, null!, null!, null!);
        var houses = new HousesPageViewModel(houseService, patientService, null!, null!);
        await patients.LoadPatients();
        await houses.LoadInitialHousesAsync();
        var patientCollection = patients.Patients;
        var houseCollection = houses.Houses;

        for (var id = 1; id <= 35; id++)
        {
            BaseViewModel.Confirmations.Enqueue(true);
            patients.DeleteCommand.Execute(id);
            BaseViewModel.Confirmations.Enqueue(true);
            houses.DeleteCommand.Execute(id);
        }

        check(ReferenceEquals(patientCollection, patients.Patients) &&
            patients.Patients.Select(patient => patient.Id).SequenceEqual(Enumerable.Range(36, 10)) &&
            patients.TotalRecords == 10, "Stationary People list refills after repeated deletions");
        check(ReferenceEquals(houseCollection, houses.Houses) &&
            houses.Houses.Select(house => house.CasaId).SequenceEqual(Enumerable.Range(36, 10)) &&
            houses.TotalHouses == 10, "Stationary Houses list refills after repeated deletions");
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, ServiceProxy>(); ((ServiceProxy)(object)proxy).Handler = handler; return proxy;
    }
    public class ServiceProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }
}
