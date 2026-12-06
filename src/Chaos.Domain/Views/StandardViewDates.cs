namespace Chaos.Domain.Views;

public static class StandardViewDates
{
    public const int UpcomingDays = 14;
    public const int RecentDays = 30;

    public static DateOnly RecentFrom(DateOnly today, int days) => today.AddDays(1 - days);
}
