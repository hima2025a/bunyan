using Bunyan.Infrastructure;

namespace Bunyan.Infrastructure.Tests;

/// <summary>
/// نص الاتصال يحمل كلمة مرور: لا يُطبع كاملًا في سجل ولا في رسالة،
/// ولو طُبع كائن الإعدادات نفسه بالخطأ.
/// </summary>
public sealed class DatabaseSettingsTests
{
    private const string Secret = "Pg-Secret-2027";

    [Fact]
    public void Describe_never_carries_the_password_or_user()
    {
        var settings = new DatabaseSettings(DatabaseProvider.Postgres,
            $"Host=db.local;Port=5433;Username=bunyan;Password={Secret};Database=bunyan");

        var described = settings.Describe();

        Assert.Equal("db.local:5433/bunyan", described);
        Assert.DoesNotContain(Secret, described);
        Assert.DoesNotContain("bunyan;", described);
    }

    [Fact]
    public void ToString_does_not_leak_the_connection_string()
    {
        var settings = new DatabaseSettings(DatabaseProvider.Postgres,
            $"Host=db.local;Port=5433;Username=bunyan;Password={Secret};Database=bunyan");

        var printed = settings.ToString();

        Assert.DoesNotContain(Secret, printed);
        Assert.DoesNotContain("Password=", printed);
        Assert.Contains("db.local", printed);
    }

    [Fact]
    public void Sqlite_description_is_the_file_path_only()
    {
        var settings = new DatabaseSettings(DatabaseProvider.Sqlite, "Data Source=/tmp/bunyan.db;Pooling=False");

        Assert.Equal("/tmp/bunyan.db", settings.Describe());
    }
}
