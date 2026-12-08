using S1;
Console.WriteLine("quickadd=" + S1Cases.QuickAdd("Pay rent every month on the 1st at 9am #home !high", "Africa/Cairo"));
Console.WriteLine("recurrence=" + S1Cases.Recurrence());
Console.WriteLine("routing=" + S1Cases.Routing());
Console.WriteLine("merge=" + S1Cases.MergeCases());
Console.WriteLine("feed=" + S1Cases.Feed());
Console.WriteLine("quickadd_utc=" + S1Cases.QuickAdd("Pay rent every month on the 1st at 9am #home !high", "UTC"));
Console.WriteLine("tz=" + S2Cases.Tz(TimeZoneInfo.FindSystemTimeZoneById));
Console.WriteLine("custom=" + S2Custom.Probe(TimeZoneInfo.FindSystemTimeZoneById));
