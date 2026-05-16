#r "nuget: Npgsql, 9.0.2"

using System;
using System.Threading.Tasks;
using Npgsql;

var connString = "Host=localhost;Port=49450;Database=iodc;Username=postgres;Password=postgres";
var conn = new NpgsqlConnection(connString);
try
{
    await conn.OpenAsync();

    var cmd = new NpgsqlCommand("DELETE FROM access.\"OpenIddictApplications\" WHERE \"ClientId\" = 'postman'", conn);
    var rowsAffected = await cmd.ExecuteNonQueryAsync();

    Console.WriteLine($"Deleted {rowsAffected} row(s) from OpenIddictApplications table.");
}
finally
{
    await conn.DisposeAsync();
}
