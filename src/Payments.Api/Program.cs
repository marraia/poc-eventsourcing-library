using System.Text.Json.Serialization;
using Payments.Api.Endpoints;
using Payments.Api.Infrastructure;
using Payments.Application;
using Marraia.EventSourcing.AspNetCore;
using Payments.Infrastructure;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddApplication()
    .AddInfrastructure(builder.Configuration,
        es => es.UseAspNetCoreContext(o => o.PerformedByHeader = "X-User-Id")); // autor de cada evento

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ExceptionToProblemDetailsHandler>();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOpenApi();

var app = builder.Build();

app.UseExceptionHandler();
app.MapOpenApi();
app.MapScalarApiReference(); // UI em /scalar
app.MapGet("/", () => Results.Redirect("/scalar")).ExcludeFromDescription();
app.MapPaymentEndpoints(includeDemoRoutes: app.Environment.IsDevelopment());
app.MapInvoiceEndpoints();
app.MapOrderEndpoints();

app.Run();

public partial class Program;
