using ACS_View.Domain.ValueObjects;

namespace ACS_View.UseCases.Services;

internal static class ImportFileClassifier
{
    internal static IReadOnlyList<string> PhoneHeaders { get; } = ["tel. celular", "tel. recado", "tel. residencial", "tel. comercial"];

    internal static bool IsPhoneHeader(List<string> row)
    {
        var headers = row.Select(SearchTextNormalizer.Normalize).ToHashSet();
        return headers.Contains("cidadao nome") && headers.Contains("cidadao dn") && PhoneHeaders.Any(headers.Contains);
    }

    // Patient files can also contain addresses: preserve the patient importer,
    // which resolves those addresses and creates complete residences itself.
    public static bool? Detect(Stream input)
    {
        var rows = new SpreadsheetReader().ReadWorksheetRows(input).Take(20).ToList();
        if (rows.Any(IsPhoneHeader))
            throw new InvalidDataException("Planilha Cadastros Detalhados: utilize a opção 'Importar telefones'.");
        if (rows.Any(row => row.Count > 3 && SearchTextNormalizer.Normalize(row[2]) == "nome" &&
                SearchTextNormalizer.Normalize(row[3]).StartsWith("data de nascimento")) &&
            rows.Any(row => row.Count > 0 && System.Text.RegularExpressions.Regex.IsMatch(row[0].Trim(), @"^15\s*-")))
            throw new InvalidDataException("Mapa do Bolsa Família: utilize a opção 'Importar mapa do Bolsa Família' para atualizar somente os benefícios.");
        if (rows.Any(row => row.Any(cell => ImportColumnAliases.Matches(cell, "Nome")))) return true;
        if (rows.Any(row => row.Any(cell => ImportColumnAliases.Matches(cell, "Rua") || ImportColumnAliases.Matches(cell, "CEP")))) return false;
        return null;
    }
}
