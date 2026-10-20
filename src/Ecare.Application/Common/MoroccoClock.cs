namespace Ecare.Application.Common;

/// <summary>
/// Heure murale Maroc, indépendante du fuseau du serveur (les App Services Azure tournent en UTC).
/// Depuis le décret 2.26.530, le Maroc est revenu définitivement à GMT le 20/09/2026 à 01:00 UTC.
/// Les données de fuseau des serveurs ne sont pas toutes à jour (l'App Service renvoyait encore
/// GMT+1 en octobre 2026, alors qu'Azure SQL renvoyait GMT) : après la bascule, l'heure Maroc
/// = UTC, sans dépendre de l'OS. Avant, on garde la règle historique du système (GMT+1 / Ramadan).
/// </summary>
public static class MoroccoClock
{
    public static readonly DateTime ReturnToGmtUtc = new(2026, 9, 20, 1, 0, 0, DateTimeKind.Utc);

    private static readonly TimeZoneInfo LegacyMoroccoTimeZone = ResolveMoroccoTimeZone();

    public static DateTime Now => FromUtc(DateTime.UtcNow);

    public static DateTime FromUtc(DateTime utcValue)
    {
        var normalizedUtc = utcValue.Kind == DateTimeKind.Utc
            ? utcValue
            : DateTime.SpecifyKind(utcValue, DateTimeKind.Utc);

        if (normalizedUtc >= ReturnToGmtUtc)
            return DateTime.SpecifyKind(normalizedUtc, DateTimeKind.Unspecified);

        return TimeZoneInfo.ConvertTimeFromUtc(normalizedUtc, LegacyMoroccoTimeZone);
    }

    private static TimeZoneInfo ResolveMoroccoTimeZone()
    {
        // ID Windows puis ID IANA (Linux) — même stratégie que FleetDateTimeHelper côté portail.
        foreach (var timeZoneId in new[] { "Morocco Standard Time", "Africa/Casablanca" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        return TimeZoneInfo.Utc;
    }
}
