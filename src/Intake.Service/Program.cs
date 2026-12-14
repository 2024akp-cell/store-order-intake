using System.Text.Json;
using System.Text.Json.Serialization;
using Intake.Domain;
using Intake.Service;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
builder.Services.AddProblemDetails();

builder.Services.AddSingleton(sp => IntakePaths.From(
    sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<IHostEnvironment>()));
builder.Services.AddSingleton(sp =>
    CapacityCatalog.Parse(File.ReadAllText(sp.GetRequiredService<IntakePaths>().CapacityConfig)));
builder.Services.AddSingleton(sp => new IntakeDatabase(sp.GetRequiredService<IntakePaths>().Database));
builder.Services.AddSingleton<IntakeProcessor>();
builder.Services.AddSingleton<IntakeLanes>();
builder.Services.AddSingleton<IDecisionChannel, FileDecisionChannel>();

builder.Services.AddHostedService<IntakeConsumer>();
builder.Services.AddHostedService<OutboxPublisher>();
builder.Services.AddHostedService<MessageFileReader>();

var app = builder.Build();

app.UseExceptionHandler();
app.MapCapacity();

app.Run();
