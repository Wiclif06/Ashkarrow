using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Ashkarrow.Api.Data;

#nullable disable

namespace Ashkarrow.Api.Data.Migrations
{
    /// <summary>Loot points remember their last item so a restock brings something different; respawn default becomes 6 h.</summary>
    [DbContext(typeof(GameDb))]
    [Migration("20261202180000_LootLastItem")]
    public partial class LootLastItem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastDefinitionId",
                table: "LootSpawnPoints",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            // The old 30-minute default becomes the 6-hour restock cycle (a value an admin chose is kept).
            migrationBuilder.Sql("UPDATE \"Settings\" SET \"LootRespawnMinutes\" = 360 WHERE \"LootRespawnMinutes\" = 30;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "LastDefinitionId", table: "LootSpawnPoints");
        }
    }
}
