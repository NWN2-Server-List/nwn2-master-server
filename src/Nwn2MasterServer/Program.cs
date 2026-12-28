using System.Text.Json;
using Nwn2MasterServer;
using Nwn2MasterServer.Api;
using Nwn2MasterServer.Net;
using Nwn2MasterServer.Tracking;

// Settings are read from the program's folder, wherever it's started from.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });

// Each applies only when a Windows service or systemd started the program.
builder.Host.UseWindowsService();
builder.Host.UseSystemd();

builder.Services.Configure<MasterOptions>(builder.Configuration.GetSection("Master"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ServerTracker>();
builder.Services.AddSingleton<ServerStore>();
builder.Services.AddSingleton<PlayerHistory>();
builder.Services.AddSingleton<AlertService>();
builder.Services.AddHostedService<MasterService>();
builder.Services.AddHostedService<FollowService>();
builder.Services.AddHostedService(services => services.GetRequiredService<AlertService>());
builder.Services.AddHostedService(services => services.GetRequiredService<PlayerHistory>());
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
builder.Services.AddCors(o => o.AddDefaultPolicy(policy => policy.AllowAnyOrigin()));

var app = builder.Build();

app.UseCors();
app.Use((context, next) =>
{
    // The data only changes when a server is polled.
    context.Response.Headers.CacheControl = "public, max-age=30";
    return next(context);
});
ServerEndpoints.Map(app);
ClientExtensionEndpoints.Map(app);

app.Run();
