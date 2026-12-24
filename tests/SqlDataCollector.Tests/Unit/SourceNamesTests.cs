using SqlDataCollector.Models;
using SqlDataCollector.Services;

namespace SqlDataCollector.Tests.Unit;

/// <summary>Default names of new extract jobs when several servers have a database of the same name.</summary>
public class SourceNamesTests
{
    private const int Izmir = 1, Ankara = 2, Target = 9;

    private static ExtractJobDef Job(int server, string schema, string table = "Orders", string db = "ERP", int target = Target, string targetDb = "DWH") => new()
    {
        ExtractJobId = server * 100, Name = $"{db}_dbo_{table}", SourceServerId = server, SourceDatabase = db, TargetServerId = target, TargetDatabase = targetDb,
        TargetSchema = schema, TargetTable = table
    };

    private static string Schema(string serverName, params ExtractJobDef[] jobs) => SourceNames.Schema(Ankara, serverName, "ERP", Target, "DWH", jobs);

    [Fact]
    public void The_server_name_is_added_only_when_another_server_has_the_same_database_name()
    {
        Assert.Equal("erp", Schema("Ankara"));
        Assert.Equal("erp", Schema("Ankara", Job(Izmir, "crm", db: "CRM")));
        Assert.Equal("ankara_erp", Schema("Ankara", Job(Izmir, "erp")));
        Assert.Equal("ankara_erp", Schema("Ankara", Job(Izmir, "ERP", db: "erp")));
        Assert.Equal("erp", Schema("Ankara", Job(Izmir, "izmir_erp")));                    // "erp" is free
        Assert.Equal("erp", Schema("Ankara", Job(Izmir, "erp", db: "Products")));          // chosen by hand for something else
        Assert.Equal("erp", Schema("Ankara", Job(Izmir, "erp", targetDb: "Other"), Job(Izmir, "erp", target: 8)));
        Assert.Equal("ankara_erp", SourceNames.Schema(Ankara, "Ankara", "ERP", 0, null, [Job(Izmir, "erp", target: 8)]));   // no target chosen yet
    }

    [Fact]
    public void A_source_keeps_the_schema_it_already_uses()
    {
        Assert.Equal("erp", Schema("Ankara", Job(Ankara, "erp"), Job(Izmir, "erp")));      // existing jobs from before
        Assert.Equal("ankara_erp", Schema("Ankara", Job(Ankara, "ankara_erp")));           // the other server's jobs were deleted
    }

    [Theory]
    [InlineData("ANKARA-ERP", "ankara_erp")]       // not ankara_erp_erp
    [InlineData("ERP", "erp_erp")]
    [InlineData("Şube 2", "sube_2_erp")]
    [InlineData("10.1.2.3", "db_10_1_2_3_erp")]
    [InlineData("---", "server2_erp")]
    public void Server_names_become_schema_names(string server, string expected) => Assert.Equal(expected, Schema(server, Job(Izmir, "erp")));

    [Fact]
    public void Two_servers_whose_names_look_the_same_stay_apart() =>
        Assert.Equal("ankara_1_erp_2", Schema("Ankara-1", Job(Izmir, "erp"), Job(3, "ankara_1_erp")));

    [Fact]
    public void Job_names_stay_unique()
    {
        Assert.Equal("ERP_dbo_Orders", SourceNames.Job("Ankara", "ERP", "dbo", "Orders", []));
        Assert.Equal("Ankara_ERP_dbo_Orders", SourceNames.Job("Ankara", "ERP", "dbo", "Orders", [Job(Izmir, "erp")]));
    }

    [Fact]
    public void Tables_filled_from_different_sources_are_found()
    {
        var mine = Job(Ankara, "erp");
        Assert.Equal(Izmir, Assert.Single(SourceNames.SharingTable(mine, "orders", [mine, Job(Izmir, "ERP"), Job(3, "erp", "Customers"), Job(4, "erp", targetDb: "Other")])).SourceServerId);
        var second = Job(Ankara, "erp"); second.ExtractJobId = 7;
        Assert.Empty(SourceNames.SharingTable(mine, "Orders", [mine, second]));            // the same source twice is no mix
        Assert.Single(SourceNames.SharingTable(new() { SourceServerId = Ankara, SourceDatabase = "ERP", TargetServerId = Target, TargetDatabase = "DWH", TargetSchema = "erp" },
            "Orders", [Job(Izmir, "erp")]));                                               // a new job has no id yet
    }
}
