using Ecare.Application.Common;

namespace Ecare.Application.Tests;

public class MoroccoClockTests
{
    [Fact]
    public void FromUtc_ConvertsToMoroccoWallClock()
    {
        // 2026-08-04 12:00 UTC => 13:00 au Maroc (GMT+1, hors Ramadan).
        var utc = new DateTime(2026, 8, 4, 12, 0, 0, DateTimeKind.Utc);

        var morocco = MoroccoClock.FromUtc(utc);

        Assert.Equal(new DateTime(2026, 8, 4, 13, 0, 0), morocco);
    }

    [Fact]
    public void FromUtc_UnspecifiedKind_IsTreatedAsUtc()
    {
        var unspecified = new DateTime(2026, 8, 4, 12, 0, 0, DateTimeKind.Unspecified);

        var morocco = MoroccoClock.FromUtc(unspecified);

        Assert.Equal(new DateTime(2026, 8, 4, 13, 0, 0), morocco);
    }

    [Fact]
    public void FromUtc_AfterReturnToGmt_IsUtc()
    {
        // Décret 2.26.530 : retour définitif à GMT le 20/09/2026.
        var utc = new DateTime(2026, 10, 19, 7, 0, 0, DateTimeKind.Utc);

        var morocco = MoroccoClock.FromUtc(utc);

        Assert.Equal(new DateTime(2026, 10, 19, 7, 0, 0), morocco);
    }

    [Fact]
    public void FromUtc_AtReturnToGmtCutover_SwitchesOffset()
    {
        // 20/09/2026 02:00 (GMT+1) => 01:00 : bascule à 01:00 UTC.
        var justBefore = new DateTime(2026, 9, 20, 0, 59, 59, DateTimeKind.Utc);
        var cutover = new DateTime(2026, 9, 20, 1, 0, 0, DateTimeKind.Utc);

        Assert.Equal(new DateTime(2026, 9, 20, 1, 59, 59), MoroccoClock.FromUtc(justBefore));
        Assert.Equal(new DateTime(2026, 9, 20, 1, 0, 0), MoroccoClock.FromUtc(cutover));
    }

    [Fact]
    public void Now_MatchesConvertedUtcNow()
    {
        var before = MoroccoClock.FromUtc(DateTime.UtcNow);
        var now = MoroccoClock.Now;
        var after = MoroccoClock.FromUtc(DateTime.UtcNow);

        Assert.InRange(now, before, after);
    }
}
