internal class Program
{
    private static void Main(string[] args)
    {
        var builder = DistributedApplication.CreateBuilder(args);


        var db = builder.AddPostgres("db")
           .WithLifetime(ContainerLifetime.Persistent)
           .WithDataVolume()
           .WithHostPort(49450);

        var iodc_db = db
            .WithLifetime(ContainerLifetime.Persistent)
            .AddDatabase("iodc");

        var apiService = builder.AddProject<Projects.IODC>("apiservice")
            .WithReference(iodc_db)
            .WaitFor(iodc_db);


        builder.Build().Run();
    }
}