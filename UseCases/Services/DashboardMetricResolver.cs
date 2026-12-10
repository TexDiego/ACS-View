using ACS_View.Application.Interfaces;
using ACS_View.Application.DTOs;
using ACS_View.Domain.ValueObjects;
using ACS_View.Domain.Enums;
using System.Collections.ObjectModel;
namespace ACS_View.UseCases.Services;

internal sealed class DashboardMetricResolver(IDashboardMetricsService dash) : IDashboardMetricResolver
{
    private DateTime? referenceDate;
    private readonly List<MetricCombination> metricCombinations = [];
    private readonly List<Dashboard> removedGeneralRootMetrics = [];
    private readonly List<Dashboard> removedHealthRootMetrics = [];
    private readonly HashSet<string> removedGeneralRootFilterKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> removedHealthRootFilterKeys = new(StringComparer.OrdinalIgnoreCase);
    private static readonly IReadOnlyDictionary<string, string> OptionalPregnancyMetricNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [DashboardFilterKeys.PregnancyDueDateSoon] = "Gestantes com DPP próxima",
        [DashboardFilterKeys.PregnancyThirdTrimester] = "Gestantes no 3º trimestre",
        [DashboardFilterKeys.PregnancyMissingDates] = "Gestantes com DUM/DPP ausente",
        [DashboardFilterKeys.PregnancyHighRisk] = "Gestantes de alto risco",
        [DashboardFilterKeys.PregnancyRiskNotInformed] = "Gestantes com risco não informado"
    };


    private ObservableCollection<Dashboard> MetricsDashboard { get; } = [];
    private ObservableCollection<Dashboard> HealthDashboard { get; } = [];
    public async Task<ResolvedDashboardMetrics> ResolveAsync(DashboardMetricPreferencesDto preferences, DateTime? referenceDate = null)
    {
        this.referenceDate = referenceDate;
        MetricsDashboard.Clear(); HealthDashboard.Clear();
        ApplyMetricPreferencesToState(preferences);
        var metrics = await dash.GetMetricsAsync(referenceDate);

        MetricsDashboard.Add(new Dashboard()
        {
            Name = "Pacientes",
            FilterKey = DashboardFilterKeys.All,
            Total = metrics.TotalPacientes
        });
        MetricsDashboard.Add(new Dashboard()
        {
            Name = "Residências",
            FilterKey = DashboardFilterKeys.Residences,
            Total = metrics.TotalResidencias
        });
        MetricsDashboard.Add(new Dashboard()
        {
            Name = "Famílias",
            FilterKey = DashboardFilterKeys.Families,
            Total = metrics.TotalFamilias
        });
        MetricsDashboard.Add(new Dashboard()
        {
            Name = "Residências vazias",
            FilterKey = DashboardFilterKeys.EmptyResidences,
            Total = metrics.TotalResidenciasVazias
        });
        MetricsDashboard.Add(new Dashboard()
        {
            Name = "Pacientes Sem Residência",
            FilterKey = DashboardFilterKeys.NoHouse,
            Total = metrics.TotalSemResidencia
        });
        MetricsDashboard.Add(new Dashboard()
        {
            Name = "Pacientes com residência sem família",
            FilterKey = DashboardFilterKeys.HouseWithoutFamily,
            Total = await dash.CountPatientsByFilterAsync(DashboardFilterKeys.HouseWithoutFamily, referenceDate)
        });
        MetricsDashboard.Add(new Dashboard()
        {
            Name = "Bolsa Família",
            FilterKey = DashboardFilterKeys.BolsaFamilia,
            Total = metrics.TotalBolsaFamilia
        });
        MetricsDashboard.Add(new Dashboard()
        {
            Name = "Idosos",
            FilterKey = DashboardFilterKeys.Elderly,
            Total = metrics.TotalIdosos
        });
        MetricsDashboard.Add(new Dashboard()
        {
            Name = "Crianças menores de 6",
            FilterKey = DashboardFilterKeys.ChildrenUnder6,
            Total = metrics.TotalCriancasMenoresDe6
        });
        MetricsDashboard.Add(new Dashboard()
        {
            Name = "Mulheres 25 a 64",
            FilterKey = DashboardFilterKeys.Women25To64,
            Summary = BuildModifierSummary(new MetricModifierSelection(nameof(Sexo.Feminino), 25, 64), "Resumo geral"),
            Total = metrics.TotalMulheres25a64
        });
        MetricsDashboard.Add(new Dashboard()
        {
            Name = "Inativos",
            FilterKey = DashboardFilterKeys.Inactive,
            Summary = "Cadastros fora das estatisticas",
            Total = metrics.TotalInativos
        });

        HealthDashboard.Add(new Dashboard()
        {
            Name = "Gestantes cadastradas",
            FilterKey = DashboardFilterKeys.Pregnant,
            Summary = "Gestação e puerpério",
            Total = metrics.TotalGestantesCadastradas
        });

        HealthDashboard.Add(new Dashboard()
        {
            Name = "Puérperas ativas",
            FilterKey = DashboardFilterKeys.ActivePuerperal,
            Summary = "Gestação e puerpério",
            Total = await dash.CountPatientsByFilterAsync(DashboardFilterKeys.ActivePuerperal, referenceDate)
        });

        HealthDashboard.Add(new Dashboard()
        {
            Name = "Crianças com vacinação atrasada",
            FilterKey = DashboardFilterKeys.ChildrenOverdueVaccines,
            Summary = "Vacinação",
            Total = metrics.TotalCriancasVacinacaoAtrasada
        });

        foreach (var optionalMetric in await BuildOptionalPregnancyMetricsAsync())
        {
            HealthDashboard.Add(optionalMetric);
        }

        foreach (var condition in await dash.GetConditionsAsync())
        {
            HealthDashboard.Add(new Dashboard()
            {
                Name = condition.Description,
                FilterKey = $"{DashboardFilterKeys.ConditionPrefix}{condition.Description}",
                Summary = "Condição monitorada",
                Total = condition.Quantity
            });
        }

        foreach (var CidMetrics in await dash.GetCidMetricsAsync(preferences.HealthOrder.Select(DashboardFilterKeys.GetBaseFilterKey).Concat(preferences.Combinations.SelectMany(c => c.GetSelectedFilterKeys())).Where(k => k.StartsWith(DashboardFilterKeys.CidPrefix, StringComparison.OrdinalIgnoreCase)).Select(k => k[DashboardFilterKeys.CidPrefix.Length..])))
        {
            HealthDashboard.Add(new Dashboard()
            {
                Name = $"{CidMetrics.Cid} - {CidMetrics.Description}",
                Cid = CidMetrics.Cid,
                FilterKey = $"{DashboardFilterKeys.CidPrefix}{CidMetrics.Cid}",
                Summary = "Condição monitorada",
                Total = CidMetrics.Quantity
            });
        }

        var configuredCids = preferences.HealthOrder.Select(DashboardFilterKeys.GetBaseFilterKey).Concat(preferences.Combinations.SelectMany(c => c.GetSelectedFilterKeys()))
            .Where(k => k.StartsWith(DashboardFilterKeys.CidPrefix, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var key in configuredCids.Where(k => !HealthDashboard.Any(m => string.Equals(m.FilterKey, k, StringComparison.OrdinalIgnoreCase))))
            HealthDashboard.Add(new Dashboard { Name = key[DashboardFilterKeys.CidPrefix.Length..], FilterKey = key, Summary = "Condição monitorada", Total = await dash.CountPatientsByFilterAsync(key, referenceDate) });
        ApplyDefaultHiddenHealthMetrics(preferences);
        ApplyRemovedRootMetrics(MetricsDashboard, removedGeneralRootFilterKeys, removedGeneralRootMetrics);
        ApplyRemovedRootMetrics(HealthDashboard, removedHealthRootFilterKeys, removedHealthRootMetrics);
        await RestoreCombinedMetricsAsync();
        ApplyDashboardOrder(MetricsDashboard, preferences.GeneralOrder);
        ApplyDashboardOrder(HealthDashboard, preferences.HealthOrder);

        return new(MetricsDashboard.ToList(), HealthDashboard.ToList(), removedGeneralRootMetrics.ToList(), removedHealthRootMetrics.ToList());
    }
    private async Task<List<Dashboard>> BuildOptionalPregnancyMetricsAsync()
    {
        var metrics = new List<Dashboard>();
        foreach (var option in OptionalPregnancyMetricNames)
        {
            metrics.Add(new Dashboard
            {
                Name = option.Value,
                FilterKey = option.Key,
                Summary = "Gestação e puerpério",
                Total = await dash.CountPatientsByFilterAsync(option.Key, referenceDate)
            });
        }

        return metrics;
    }

    private void ApplyDefaultHiddenHealthMetrics(DashboardMetricPreferencesDto preferences)
    {
        var persistedHealthOrder = preferences.HealthOrder.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var filterKey in OptionalPregnancyMetricNames.Keys)
        {
            if (!persistedHealthOrder.Contains(filterKey))
            {
                removedHealthRootFilterKeys.Add(filterKey);
            }
        }
    }
    private static void ApplyRemovedRootMetrics(
        ObservableCollection<Dashboard> dashboard,
        HashSet<string> removedRootFilterKeys,
        List<Dashboard> removedRootMetrics)
    {
        removedRootMetrics.Clear();

        foreach (var metric in dashboard
                     .Where(metric =>
                         !metric.IsCombination &&
                         removedRootFilterKeys.Contains(metric.FilterKey))
                     .ToList())
        {
            dashboard.Remove(metric);
            removedRootMetrics.Add(metric);
        }
    }

    private async Task RestoreCombinedMetricsAsync()
    {
        foreach (var combination in metricCombinations)
        {
            var targetDashboard = combination.IsHealth ? HealthDashboard : MetricsDashboard;
            var rootMetrics = combination.IsHealth
                ? HealthDashboard.Concat(MetricsDashboard)
                : MetricsDashboard;

            var metrics = combination.FilterKeys
                .Select(filterKey => rootMetrics.FirstOrDefault(metric =>
                    !metric.IsCombination &&
                    string.Equals(metric.FilterKey, filterKey, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (metrics.Any(metric => metric is null))
            {
                continue;
            }

            var selectedMetrics = metrics.OfType<Dashboard>().ToList();
            var filterKeys = selectedMetrics.Select(metric => metric.FilterKey).ToList();
            var modifiers = new MetricModifierSelection(
                combination.SexModifier,
                combination.MinimumAgeModifier,
                combination.MaximumAgeModifier);

            if (!DashboardMetricCombinationRules.CanCombine(
                    filterKeys,
                    combination.IsHealth,
                    modifiers.Sex,
                    modifiers.MinimumAge,
                    modifiers.MaximumAge))
            {
                continue;
            }

            var combinationKey = GetCombinationFilterKey(combination);
            if (targetDashboard.Any(metric => string.Equals(metric.FilterKey, combinationKey, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var total = await dash.CountPatientsByFilterAsync(combinationKey, referenceDate);
            targetDashboard.Add(CreateCombinedDashboard(
                selectedMetrics,
                combinationKey,
                total,
                BuildModifierSummary(modifiers, GetDefaultSummary(combination.IsHealth))));
        }
    }

    private static Dashboard CreateCombinedDashboard(IReadOnlyList<Dashboard> metrics, string combinationKey, int total, string summary)
    {
        return new Dashboard
        {
            Name = metrics.Count == 0 ? "Pacientes" : string.Join(" + ", metrics.Select(metric => metric.Name)),
            FilterKey = combinationKey,
            Summary = summary,
            Total = total,
            IsCombination = true
        };
    }
    private static string GetDefaultSummary(bool isHealth)
    {
        return isHealth ? "Condição monitorada" : "Resumo geral";
    }

    private static string BuildModifierSummary(MetricModifierSelection modifiers, string fallback)
    {
        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(modifiers.Sex))
        {
            parts.Add(modifiers.Sex);
        }

        var ageSummary = (modifiers.MinimumAge, modifiers.MaximumAge) switch
        {
            (not null, not null) => $"{modifiers.MinimumAge} a {modifiers.MaximumAge} anos",
            (not null, null) => $"a partir de {modifiers.MinimumAge} anos",
            (null, not null) => $"até {modifiers.MaximumAge} anos",
            _ => null
        };

        if (!string.IsNullOrWhiteSpace(ageSummary))
        {
            parts.Add(ageSummary);
        }

        return parts.Count == 0 ? fallback : string.Join(" · ", parts);
    }

    private void ApplyMetricPreferencesToState(DashboardMetricPreferencesDto preferences)
    {
        metricCombinations.Clear();
        removedGeneralRootFilterKeys.Clear();
        removedHealthRootFilterKeys.Clear();

        foreach (var filterKey in preferences.RemovedGeneralRootFilterKeys.Where(key => !string.IsNullOrWhiteSpace(key)))
        {
            removedGeneralRootFilterKeys.Add(filterKey);
        }

        foreach (var filterKey in preferences.RemovedHealthRootFilterKeys.Where(key => !string.IsNullOrWhiteSpace(key)))
        {
            removedHealthRootFilterKeys.Add(filterKey);
        }

        foreach (var combination in preferences.Combinations)
        {
            var filterKeys = combination.GetSelectedFilterKeys();
            var isHealth = filterKeys.Count > 0 && combination.IsHealth;

            if (!DashboardMetricCombinationRules.CanCombine(
                    filterKeys,
                    isHealth,
                    combination.SexModifier,
                    combination.MinimumAgeModifier,
                    combination.MaximumAgeModifier))
            {
                continue;
            }

            metricCombinations.Add(new MetricCombination(
                isHealth,
                filterKeys.ToList(),
                combination.SexModifier,
                combination.MinimumAgeModifier,
                combination.MaximumAgeModifier));
        }
    }
    private static void ApplyDashboardOrder(ObservableCollection<Dashboard> dashboard, IReadOnlyList<string> persistedOrder)
    {
        if (dashboard.Count <= 1 || persistedOrder.Count == 0)
        {
            return;
        }

        var order = persistedOrder
            .Select((filterKey, index) => new { filterKey, index })
            .GroupBy(item => item.filterKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().index, StringComparer.OrdinalIgnoreCase);

        var orderedItems = dashboard
            .Select((metric, index) => new { metric, index })
            .OrderBy(item => order.TryGetValue(item.metric.FilterKey, out var persistedIndex) ? persistedIndex : int.MaxValue)
            .ThenBy(item => item.index)
            .Select(item => item.metric)
            .ToList();

        dashboard.Clear();
        foreach (var metric in orderedItems)
        {
            dashboard.Add(metric);
        }
    }

    private static string GetCombinationFilterKey(MetricCombination combination)
    {
        var baseCombinationKey = GetDerivedBaseFilterKey(combination.FilterKeys);

        return DashboardFilterKeys.CreateModified(
            baseCombinationKey,
            combination.SexModifier,
            combination.MinimumAgeModifier,
            combination.MaximumAgeModifier);
    }

    private sealed record MetricModifierSelection(string? Sex = null, int? MinimumAge = null, int? MaximumAge = null);

    private static string GetDerivedBaseFilterKey(IReadOnlyList<string> filterKeys) => filterKeys.Count switch
    {
        0 => DashboardFilterKeys.All,
        1 => filterKeys[0],
        _ => DashboardFilterKeys.CreateCombination(filterKeys)
    };

    private sealed record MetricCombination(
        bool IsHealth,
        List<string> FilterKeys,
        string? SexModifier,
        int? MinimumAgeModifier,
        int? MaximumAgeModifier);
}
