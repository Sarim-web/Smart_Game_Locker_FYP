using GAMORAX.Service;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "GAMORAX");   // also runs as a normal console app
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
