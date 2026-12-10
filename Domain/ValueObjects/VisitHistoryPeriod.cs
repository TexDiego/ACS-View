namespace ACS_View.Domain.ValueObjects;

public static class VisitHistoryPeriod
{
    public static DateTime Start(DateTime today) => today.Date.AddYears(-1);

    public static DateTime FirstVisibleMonth(DateTime today)
    {
        var start = Start(today);
        return new DateTime(start.Year, start.Month, 1);
    }
}
