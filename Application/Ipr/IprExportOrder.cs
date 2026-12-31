using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using ProjectManagement.Infrastructure.Data;

namespace ProjectManagement.Application.Ipr;

/// <summary>
/// Puts export rows in the order chosen on the register, by the same rules as inOrder() in
/// register-view.js: rows without the value stay at the end both ways, equal ones keep the
/// register's own order, and numbers inside a text count as numbers.
/// </summary>
internal static class IprExportOrder
{
    private static readonly StringComparer TextOrder = StringComparer.Create(CultureInfo.GetCultureInfo("en"), ignoreCase: true);

    public static IReadOnlyList<IprExportRowDto> Apply(IReadOnlyList<IprExportRowDto> rows, string? sort)
    {
        if (string.IsNullOrEmpty(sort))
        {
            return rows;
        }

        var descending = sort[0] == '-';
        return (descending ? sort[1..] : sort) switch
        {
            // The register names a record without a title "Untitled record" and sorts it there.
            "title" => ByText(rows, row => string.IsNullOrWhiteSpace(row.Title) ? "Untitled record" : row.Title, descending),
            "project" => ByText(rows, row => row.ProjectName, descending),
            "type" => ByText(rows, row => row.Type.ToString(), descending),
            // The enum runs pending, granted, rejected, withdrawn, as the register sorts them.
            "status" => By(rows, row => (int?)IprStatusPolicy.Normalize(row.Status), Comparer<int?>.Default, descending),
            "filed" => By(rows, row => row.FiledAtUtc, Comparer<DateTimeOffset?>.Default, descending),
            "granted" => By(rows, row => row.GrantedAtUtc, Comparer<DateTimeOffset?>.Default, descending),
            _ => rows
        };
    }

    private static IReadOnlyList<IprExportRowDto> ByText(IReadOnlyList<IprExportRowDto> rows, Func<IprExportRowDto, string?> value, bool descending)
        => By(rows, row => NumberAware(value(row)), TextOrder, descending);

    private static IReadOnlyList<IprExportRowDto> By<T>(IReadOnlyList<IprExportRowDto> rows, Func<IprExportRowDto, T?> value, IComparer<T> order, bool descending)
    {
        // LINQ's ordering is stable in both directions, so equal rows keep the order they came in.
        var withValueFirst = rows.OrderBy(row => value(row) is null);
        return (descending ? withValueFirst.ThenByDescending(value, order!) : withValueFirst.ThenBy(value, order!)).ToList();
    }

    // "Kit 9" before "Kit 10": every run of digits is brought to one length.
    private static string? NumberAware(string? text)
        => string.IsNullOrWhiteSpace(text) ? null : Regex.Replace(text, "[0-9]+", run => run.Value.TrimStart('0').PadLeft(20, '0'));
}
