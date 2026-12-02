using System.Text.RegularExpressions;

namespace Ecare.Application.Tests;

/// <summary>
/// Garde-fou : une fonction (CAST, LTRIM, RTRIM, TRY_CONVERT...) appliquée à une colonne de
/// Ecare_Order_Legend dans un WHERE ou une jointure empêche SQL Server d'utiliser les index
/// (IX_EOL_RFIDCard, IX_EOL_CodeSapCommande) : chaque appel relit toute la table.
/// On normalise le paramètre, jamais la colonne.
/// </summary>
public class LegendSqlSargabilityTests
{
    private static readonly Regex WrappedRfidColumn = new(
        @"(CAST|LTRIM|RTRIM)\s*\(\s*(LTRIM\s*\(\s*RTRIM\s*\(\s*)?(CAST\s*\(\s*)?([A-Za-z_]+\.)?RFIDCard\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ConvertedSalesDocumentJoin = new(
        @"TRY_CONVERT\s*\(\s*BIGINT\s*,\s*([A-Za-z_]+\.)?SalesDocument\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [Fact]
    public void RfidCardColumn_IsNeverWrappedInAFunction()
    {
        var offenders = FindInSources(WrappedRfidColumn);

        Assert.True(offenders.Count == 0,
            "RFIDCard enveloppée dans une fonction (index inutilisable) :\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void LegendBusinessReport_DoesNotConvertSapDocumentsRowByRow()
    {
        var offenders = FindInSources(ConvertedSalesDocumentJoin, "GetLegendBusinessQueryHandler.cs");

        Assert.True(offenders.Count == 0,
            "TRY_CONVERT sur SapOrderArchives.SalesDocument (lecture complète des archives) :\n" + string.Join("\n", offenders));
    }

    private static List<string> FindInSources(Regex pattern, string? onlyFile = null)
    {
        var srcDir = Path.Combine(FindRepoRoot(), "src");
        var files = Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => onlyFile is null || Path.GetFileName(f) == onlyFile);

        var offenders = new List<string>();
        foreach (var file in files)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.TrimStart().StartsWith("--") || line.TrimStart().StartsWith("//"))
                    continue;
                if (pattern.IsMatch(line))
                    offenders.Add($"{Path.GetRelativePath(srcDir, file)}:{i + 1}: {line.Trim()}");
            }
        }
        return offenders;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Ecare.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Ecare.sln introuvable au-dessus du dossier de test.");
    }
}
