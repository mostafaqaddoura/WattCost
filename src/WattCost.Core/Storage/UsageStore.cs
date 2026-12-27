using System.Text.Json;
using Microsoft.Data.Sqlite;
using WattCost.Core.Energy;

namespace WattCost.Core.Storage;

/// <summary>Price of one kWh. The currency is only a sign the user types: changing it never changes or converts an amount.</summary>
public sealed record Price(decimal PerKwh, string Currency);

/// <summary>Energy used in one quarter of an hour at one price. Price is null when none was set yet.</summary>
public sealed record UsageSlot(DateTimeOffset Start, double Seconds, double MeasuredWh, double EstimatedWh, double LossWh, double MarginWh, Price? Price)
{
    public double WallWh => MeasuredWh + EstimatedWh + LossWh;
}

/// <summary>
/// The usage history. Quarter-hour slots keep the file small and still fit time zones with :30 and :45 offsets.
/// Each slot keeps the price it was recorded with, so a new price never rewrites old costs. All prices share one currency sign.
/// </summary>
public sealed class UsageStore : IDisposable
{
    public const int SlotSeconds = 900;
    private const long MicrosPerUnit = 1_000_000;
    private const int NoPrice = 0;

    private readonly SqliteConnection _db;
    private readonly Lock _gate = new();
    private long _priceId;

    public UsageStore(string path)
    {
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Execute("""
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            CREATE TABLE IF NOT EXISTS prices(id INTEGER PRIMARY KEY, micros INTEGER NOT NULL, currency TEXT NOT NULL, since INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS usage(
                slot INTEGER NOT NULL, price_id INTEGER NOT NULL, seconds REAL NOT NULL,
                measured_wh REAL NOT NULL, estimated_wh REAL NOT NULL, loss_wh REAL NOT NULL, margin_wh REAL NOT NULL,
                PRIMARY KEY(slot, price_id)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
            PRAGMA user_version=1;
            -- Up to version 1.0.0 every price kept its own sign.
            UPDATE prices SET currency=(SELECT currency FROM prices ORDER BY id DESC LIMIT 1);
            """);
        using var c = Command("SELECT id, micros, currency FROM prices ORDER BY id DESC LIMIT 1");
        using var r = c.ExecuteReader();
        if (r.Read()) (_priceId, CurrentPrice) = (r.GetInt64(0), new Price((decimal)r.GetInt64(1) / MicrosPerUnit, r.GetString(2)));
    }

    public Price? CurrentPrice { get; private set; }

    public void SetPrice(Price price, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(price);
        lock (_gate)
        {
            if (price == CurrentPrice) return;
            using var transaction = _db.BeginTransaction();
            using var rename = Command("UPDATE prices SET currency=$c", ("$c", price.Currency));
            rename.Transaction = transaction;
            rename.ExecuteNonQuery();
            if (price.PerKwh == CurrentPrice?.PerKwh)
            {
                transaction.Commit();
                CurrentPrice = price;
                return;
            }
            using var insert = Command("INSERT INTO prices(micros, currency, since) VALUES($m, $c, $s) RETURNING id",
                ("$m", (long)decimal.Round(price.PerKwh * MicrosPerUnit)), ("$c", price.Currency), ("$s", now.ToUnixTimeSeconds()));
            insert.Transaction = transaction;
            var id = (long)insert.ExecuteScalar()!;

            // Usage recorded before any price existed takes the first price the user enters.
            using var adopt = Command("UPDATE usage SET price_id=$id WHERE price_id=$none", ("$id", id), ("$none", NoPrice));
            adopt.Transaction = transaction;
            adopt.ExecuteNonQuery();
            transaction.Commit();
            (_priceId, CurrentPrice) = (id, price);
        }
    }

    public void Add(IReadOnlyCollection<EnergySlice> slices)
    {
        ArgumentNullException.ThrowIfNull(slices);
        if (slices.Count == 0) return;
        lock (_gate)
        {
            using var transaction = _db.BeginTransaction();
            foreach (var slot in slices.GroupBy(s => s.Time.ToUnixTimeSeconds() / SlotSeconds))
            {
                using var c = Command("""
                    INSERT INTO usage VALUES($slot, $price, $sec, $m, $e, $l, $g)
                    ON CONFLICT(slot, price_id) DO UPDATE SET seconds=seconds+excluded.seconds,
                        measured_wh=measured_wh+excluded.measured_wh, estimated_wh=estimated_wh+excluded.estimated_wh,
                        loss_wh=loss_wh+excluded.loss_wh, margin_wh=margin_wh+excluded.margin_wh
                    """,
                    ("$slot", slot.Key), ("$price", _priceId), ("$sec", slot.Sum(s => s.Seconds)),
                    ("$m", slot.Sum(s => s.MeasuredWh)), ("$e", slot.Sum(s => s.EstimatedWh)),
                    ("$l", slot.Sum(s => s.LossWh)), ("$g", slot.Sum(s => s.MarginWh)));
                c.Transaction = transaction;
                c.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    /// <summary>Deletes the same slots that <see cref="Read"/> gives.</summary>
    public void Delete(DateTimeOffset from, DateTimeOffset to)
    {
        lock (_gate)
        {
            using var c = Command("DELETE FROM usage WHERE slot >= $from AND slot < $to", ("$from", FirstSlot(from)), ("$to", EndSlot(to)));
            c.ExecuteNonQuery();
        }
    }

    private static long FirstSlot(DateTimeOffset from) => from.ToUnixTimeSeconds() / SlotSeconds;
    private static long EndSlot(DateTimeOffset to) => (to.ToUnixTimeSeconds() + SlotSeconds - 1) / SlotSeconds;

    public IReadOnlyList<UsageSlot> Read(DateTimeOffset from, DateTimeOffset to)
    {
        lock (_gate)
        {
            using var c = Command("""
                SELECT slot, seconds, measured_wh, estimated_wh, loss_wh, margin_wh, micros, currency
                FROM usage LEFT JOIN prices ON prices.id = usage.price_id
                WHERE slot >= $from AND slot < $to ORDER BY slot
                """, ("$from", FirstSlot(from)), ("$to", EndSlot(to)));
            using var r = c.ExecuteReader();
            var list = new List<UsageSlot>();
            while (r.Read())
                list.Add(new UsageSlot(DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0) * SlotSeconds),
                    r.GetDouble(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4), r.GetDouble(5),
                    r.IsDBNull(6) ? null : new Price((decimal)r.GetInt64(6) / MicrosPerUnit, r.GetString(7))));
            return list;
        }
    }

    public T? GetSetting<T>(string key) where T : class
    {
        lock (_gate)
        {
            using var c = Command("SELECT value FROM settings WHERE key=$k", ("$k", key));
            if (c.ExecuteScalar() is not string json) return null;
            try { return JsonSerializer.Deserialize<T>(json); }
            catch (JsonException) { return null; }
        }
    }

    public void RemoveSetting(string key)
    {
        lock (_gate)
        {
            using var c = Command("DELETE FROM settings WHERE key=$k", ("$k", key));
            c.ExecuteNonQuery();
        }
    }

    public void SetSetting<T>(string key, T value) where T : class
    {
        lock (_gate)
        {
            using var c = Command("INSERT INTO settings VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                ("$k", key), ("$v", JsonSerializer.Serialize(value)));
            c.ExecuteNonQuery();
        }
    }

    private void Execute(string sql)
    {
        using var c = Command(sql);
        c.ExecuteNonQuery();
    }

    // Callers pass constant SQL; every value goes through a parameter.
    private SqliteCommand Command(string sql, params ReadOnlySpan<(string Name, object Value)> values)
    {
        var c = _db.CreateCommand();
#pragma warning disable CA2100
        c.CommandText = sql;
#pragma warning restore CA2100
        foreach (var (name, value) in values) c.Parameters.AddWithValue(name, value);
        return c;
    }

    public void Dispose() => _db.Dispose();
}
