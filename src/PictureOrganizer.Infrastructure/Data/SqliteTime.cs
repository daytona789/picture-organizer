namespace PictureOrganizer.Infrastructure.Data;

/// <summary>UTC ISO-8601 round-trip conversions for SQLite TEXT timestamps.</summary>
internal static class SqliteTime
{
    public static string Write(DateTimeOffset value) => value.ToUniversalTime().ToString("O");

    public static DateTimeOffset Read(string stored) =>
        DateTimeOffset.Parse(stored, styles: System.Globalization.DateTimeStyles.RoundtripKind);
}
