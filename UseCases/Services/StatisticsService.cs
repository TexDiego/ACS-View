using ACS_View.Application.Interfaces;
using ACS_View.Application.DTOs;
using System.Globalization;
using ACS_View.Domain.Enums;
namespace ACS_View.UseCases.Services;

internal sealed class StatisticsService : IStatisticsService
{
    internal static double? Percent(double? value, double? total) => total > 0 && value.HasValue ? value * 100 / total : null;
    internal static double? Variation(double? current, double? previous) => previous > 0 && current.HasValue ? (current - previous) * 100 / previous : null;
    internal static (double? Mean, double? Deviation, double? Cv) Moments(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return (null, null, null);
        var mean = values.Average();
        if (values.Count < 2) return (mean, null, null);
        var deviation = Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / values.Count);
        return (mean, deviation, mean > 0 ? deviation / mean * 100 : null);
    }
    // Resolve names by semantic identity, newest competence first, for both pickers and charts.
    internal static List<HistoricalMetricOption> MetricOptions(IEnumerable<MonthlySnapshotDto> history, string group) => history
        .OrderByDescending(h => h.Snapshot.Year).ThenByDescending(h => h.Snapshot.Month)
        .SelectMany(h => h.Metrics).Where(m => m.MetricGroup == group)
        .GroupBy(m => m.MetricKey, StringComparer.Ordinal).Select(g => new HistoricalMetricOption(g.Key, g.First().DisplayName))
        .OrderBy(m => m.Name).ThenBy(m => m.Key, StringComparer.Ordinal).ToList();

    public StatisticsResultDto Calculate(IReadOnlyList<MonthlySnapshotDto> history, StatisticsFilterDto f)
    {
        if (f.Months is not (3 or 6 or 12)) throw new ArgumentOutOfRangeException(nameof(f));
        var dates = Enumerable.Range(0, f.Months).Select(i => f.ReferenceMonth.AddMonths(i - f.Months + 1)).ToList();
        var months = dates.Select(d => history.FirstOrDefault(h => h.Snapshot.Year == d.Year && h.Snapshot.Month == d.Month)).ToList();
        var partialCount = months.Count(h=>h?.Snapshot.Status==SnapshotStatus.Provisional);
        var context = partialCount>0 ? $" {partialCount} competência(s) em aberto: resultados parciais, sujeitos a atualização." : "";
        if(months.Any(h=>h?.VisitsFromHistory==true)) context += " Visitas consultadas no histórico atualizado, incluindo importações.";
        if(months.Any(h=>h?.VisitsUpdatedAfterClosing==true)) context += " Há visitas posteriores ao fechamento; o arquivo mensal original permanece preservado.";
        var current = months.LastOrDefault(); var charts = new List<StatisticsChartDto>();
        var group = f.Category == "Saúde" ? "health" : "general";
        var catalog = MetricOptions(history, group).ToDictionary(m => m.Key, m => m.Name, StringComparer.Ordinal);
        var keys = new[] { f.MetricKey, f.ComparisonKey }.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k!).Distinct(StringComparer.Ordinal).ToList();
        string MetricName(string key) => catalog.GetValueOrDefault(key, key);
        Domain.Entities.MonthlyMetricSnapshot? MetricAt(MonthlySnapshotDto? h, string key) => h?.Snapshot.HasPopulation == true
            ? h.Metrics.FirstOrDefault(m => m.MetricGroup == group && m.MetricKey == key) : null;
        StatisticsResultDto Result(string summary,int available) => new(
            charts.Select(chart=>chart with {Description=chart.Description+context,
                Caption=chart.Kind is "line" or "barline" or "stacked" or "heatmap" || chart.Title.StartsWith("Resultados acumulados",StringComparison.Ordinal)
                    ? $"{dates[0]:MM/yyyy}–{f.ReferenceMonth:MM/yyyy}"+(partialCount>0?" · * parcial":"")
                    : $"{f.ReferenceMonth:MM/yyyy}"+(current?.Snapshot.Status==SnapshotStatus.Provisional?" · parcial":"")}).ToList(),summary+context,available);
        string Title(DateTime d) => d.ToString("MM/yy", CultureInfo.GetCultureInfo("pt-BR"));
        double? Demo(MonthlySnapshotDto? h, string dim, string key) => h?.Snapshot.HasPopulation == true ? h.Demographics.FirstOrDefault(x => x.DimensionKey == dim && x.CategoryKey == key)?.Value : null;
        double? Visit(MonthlySnapshotDto? h, string key) => h?.Snapshot.HasVisits == true ? h.Visits.FirstOrDefault(x => x.CategoryKey == key)?.Value : null;
        void Trend(string title, IEnumerable<(string Name, Func<MonthlySnapshotDto?, double?> Read)> series, string kind = "line", string description = "Evolução mensal; lacunas indicam dados indisponíveis.") => charts.Add(new(title, kind, series.Select(s => new ChartSeriesDto(s.Name, months.Select((h, i) => new ChartDataPointDto(Title(dates[i])+(h?.Snapshot.Status==SnapshotStatus.Provisional?"*":""), s.Read(h))).ToList())).ToList(), description));
        void Distribution(string title, string kind, string dim, IEnumerable<string> keys)
        {
            var total = Demo(current, "Population", "total");
            var points = keys.Select(k => new ChartDataPointDto(Label(k), Demo(current, dim, k), total)).ToList();
            charts.Add(new(title,kind,[new(title,points)],"Distribuição na competência de referência. Percentuais usam a população capturada."));
        }
        if (f.Category == "População")
        {
            Distribution("Distribuição por sexo", "donut", "Sex", ["female", "male", "indeterminate", "unknown"]);
            Distribution("Distribuição por idade", "bar", "AgeGroup", MonthlyDemographicAggregation.Ages);
            charts.Add(new("Pirâmide populacional", "pyramid", new[] { "female", "male" }.Select(sex => new ChartSeriesDto(Label(sex), MonthlyDemographicAggregation.Ages.Where(a => a != "unknown").Select(a => new ChartDataPointDto(Label(a), Demo(current, "AgeGroupBySex", a + ":" + sex),Demo(current,"Population","total"))).ToList())).ToList(), "Sexos indeterminado/não informado e idade não informada constam nas distribuições complementares."));
            Trend("População cadastrada", [("População", h => Demo(h, "Population", "total"))]);
            Trend("Famílias e residências", [("Famílias", h => Demo(h, "Territory", "families")), ("Residências", h => Demo(h, "Territory", "residences"))]);
            charts.Add(new("Ocupação das residências", "donut", [new("Residências", new[] { "occupied", "empty" }.Select(k => new ChartDataPointDto(Label(k), Demo(current, "ResidenceOccupancy", k))).ToList())], "Sem residência vinculada: " + N(Demo(current, "Territory", "no-house"))));
        }
        else if (f.Category == "Saúde")
        {
            const string description = "Condições podem coexistir. Cada percentual utiliza o denominador elegível da métrica; sem denominador válido, mostra-se apenas a quantidade.";
            ChartDataPointDto Point(string key, string label)
            {
                var metric = MetricAt(current, key);
                return new(label, metric?.Value, metric?.Denominator >= metric?.Value ? metric.Denominator : null);
            }
            if (keys.Count > 1)
                charts.Add(new("Comparação de indicadores", "grouped", keys.Select(key => new ChartSeriesDto(
                    MetricName(key), [Point(key, Title(f.ReferenceMonth))], key)).ToList(), description));
            else
            {
                var selectedKeys = keys.Count > 0 ? keys : current?.Snapshot.HasPopulation == true
                    ? current.Metrics.Where(m => m.MetricGroup == "health").Select(m => m.MetricKey).ToList() : [];
                charts.Add(new("Condições de saúde", "bar", [new("Pessoas", selectedKeys.Select(key => Point(key, MetricName(key))).ToList())], description));
            }
        }
        else
        {
            var externalMonths = months.Select(h => h?.ExternalVisits).OfType<ExternalVisitTotalsDto>().ToList();
            if (externalMonths.Count > 0)
                Trend("Visitas externas por mês", [
                    ("Realizadas", h => h?.ExternalVisits?.Completed),
                    ("Ausentes", h => h?.ExternalVisits?.Absent),
                    ("Recusadas", h => h?.ExternalVisits?.Refused)
                ], "stacked", "Registros externos do último ano. O primeiro mês pode cobrir apenas parte da competência.");
            Trend("Resultados mensais", new[] { "Completed", "Absent", "Refused", "other" }.Select(k => (Label(k), (Func<MonthlySnapshotDto?, double?>)(h => Visit(h, k)))), "stacked");
            if (months.Any(h => Visit(h, "sex:female").HasValue))
                Trend("Visitas por sexo", new[] { "female", "male", "indeterminate", "unknown" }
                    .Select(key => (Label(key), (Func<MonthlySnapshotDto?, double?>)(h => Visit(h, "sex:" + key)))), "stacked", "Sexo cadastral na consulta dos registros; pode diferir do informado no evento histórico.");
            var valid = months.Where(h => h?.Snapshot.HasVisits == true).ToList();
            var totals = new[] { "Completed", "Absent", "Refused", "other" }.Select(k => new ChartDataPointDto(Label(k), valid.Count == 0 ? null : valid.Sum(h => Visit(h, k) ?? 0))).ToList();
            charts.Add(new("Resultados acumulados do período", "donut", [new("Visitas", totals)], "Categorias mutuamente exclusivas. Total de registros: " + N(valid.Count == 0 ? null : valid.Sum(h => Visit(h, "total") ?? 0))));
            var completed = valid.Where(h=>h!.Snapshot.Status==SnapshotStatus.Closed).Select(h => Visit(h, "Completed")).Where(v => v.HasValue).Select(v => v!.Value).ToList();
            var (mean, sd, cv) = Moments(completed);
            Trend("Regularidade das visitas realizadas", [("Realizadas", h => Visit(h, "Completed")), ("Média de meses encerrados", h => mean)], "barline", "Meses em aberto não entram na média/regularidade. Desvio padrão populacional: " + N(sd) + "; CV: " + N(cv) + "%. Indicadores descritivos; férias, feriados e afastamentos influenciam os volumes.");
            var lineKeys = months.Where(h => h != null).SelectMany(h => h!.Visits).Where(v => v.CategoryKey.StartsWith("line:")).Select(v => v.CategoryKey).Distinct().Order().ToList();
            charts.Add(new("Linhas de acompanhamento por mês", "heatmap", lineKeys.Select(k => new ChartSeriesDto(Label(k), months.Select((h, i) => new ChartDataPointDto(Title(dates[i]), Visit(h, k))).ToList())).ToList(), "Uma visita pode pertencer a várias linhas. Cinza indica dado indisponível; zero tem intensidade mínima."));
            var chosen = new[] { f.MetricKey, f.ComparisonKey }.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToList();
            if (chosen.Count > 0) Trend("Evolução dos indicadores de visitas", chosen.Select(k => (Label(k!), (Func<MonthlySnapshotDto?, double?>)(h => Visit(h, k!)))));
            var sum = totals.Sum(x => x.Value ?? 0);
            var summary = $"{valid.Count}/{f.Months} competências com visitas. Média realizadas (meses encerrados): {N(mean)}; maior: {N(completed.Count > 0 ? completed.Max() : null)}; menor: {N(completed.Count > 0 ? completed.Min() : null)}. Realização: {N(Percent(totals[0].Value, sum))}%; ausência: {N(Percent(totals[1].Value, sum))}%; recusa: {N(Percent(totals[2].Value, sum))}%. Variação das realizadas frente ao mês anterior: {N(months.Count > 1 ? Variation(Visit(current, "Completed"), Visit(months[^2], "Completed")) : null)}%. Sem classificação histórica: {N(valid.Count > 0 ? valid.Sum(h => Visit(h, "unclassified") ?? 0) : null)}.";
            if (externalMonths.Count > 0)
                summary = $"Visitas externas no período — {externalMonths.Sum(v => v.Total)} no total, {externalMonths.Sum(v => v.Completed)} realizadas, {externalMonths.Sum(v => v.Absent)} ausentes e {externalMonths.Sum(v => v.Refused)} recusadas.\n" + summary;
            return Result(summary,valid.Count);
        }
        if (keys.Count > 0) charts.Add(new("Evolução dos indicadores selecionados", "line", keys.Select(key => new ChartSeriesDto(
            MetricName(key), months.Select((h, i) => new ChartDataPointDto(Title(dates[i]) + (h?.Snapshot.Status == SnapshotStatus.Provisional ? "*" : ""), MetricAt(h, key)?.Value)).ToList(), key)).ToList(),
            "Evolução mensal; lacunas indicam dados indisponíveis."));
        var available = months.Count(h => h?.Snapshot.HasPopulation == true);
        return Result($"{available}/{f.Months} competências com dados populacionais. Distribuições: {f.ReferenceMonth:MM/yyyy}. Valores retratam a data da captura; consulte as limitações de cada consolidado.", available);
    }
    private static string N(double? v) => v?.ToString("0.##", CultureInfo.GetCultureInfo("pt-BR")) ?? "indisponível";
    internal static string Label(string k) => k.Replace("line:", "").Replace("sex:", "") switch
    {
        "total" => "Total de registros",
        "female" => "Feminino",
        "male" => "Masculino",
        "indeterminate" => "Indeterminado",
        "unknown" => "Não informado",
        "0" => "Menores de 1 ano",
        "80+" => "80 anos ou mais",
        "occupied" => "Ocupadas",
        "empty" => "Vazias",
        "Completed" => "Realizadas",
        "Absent" => "Ausentes",
        "Refused" => "Recusadas",
        "other" => "Outros resultados",
        "Child" => "Desenvolvimento infantil",
        "Pregnancy" => "Gestantes",
        "Postpartum" => "Puérperas",
        "Hypertension" => "Hipertensos",
        "Diabetes" => "Diabéticos",
        "Elderly" => "Idosos",
        "BolsaFamilia" => "Bolsa Família",
        "Bpc" => "BPC",
        "NoVulnerability" => "Sem vulnerabilidades",
        _ => k
    };
}
