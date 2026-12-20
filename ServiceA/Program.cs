using CoreWCF;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using ServiceA;
using ServiceB;
using Swashbuckle.AspNetCore.SwaggerGen;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<AssignmentOptions>(builder.Configuration.GetSection("Assignment"));

builder.Services.AddGrpcClient<CapacityService.CapacityServiceClient>(o =>
    o.Address = new Uri(builder.Configuration["CapacityService:Address"]
        ?? throw new InvalidOperationException("CapacityService:Address is not configured")));

builder.Services.AddJwtSecurity(builder.Configuration);
builder.Services.AddSingleton<SubscriptionHub>();
builder.Services.AddSingleton<EnrolmentService>();

builder.Services.AddServiceModelServices().AddServiceModelMetadata();
builder.Services.AddSingleton<IServiceBehavior, UseRequestHeadersForMetadataAddressBehavior>();
builder.Services.AddTransient<AvailabilityService>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo { Title = "Service A - Enrolment API", Version = "v1" });
    o.SchemaFilter<ExampleSchemaFilter>();
    o.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Signed JWT access token (HS256). Generate one with tools/New-Token.ps1."
    });
    o.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

app.UseServiceModel(sb =>
{
    sb.AddService<AvailabilityService>();
    sb.AddServiceEndpoint<AvailabilityService, IAvailabilityService>(new BasicHttpBinding(), "/soap/availability");
    app.Services.GetRequiredService<ServiceMetadataBehavior>().HttpGetEnabled = true;
});

app.UseSwagger();
app.UseSwaggerUI();

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
app.UseAuthentication();
app.UseAuthorization();

static IResult Fail(Outcome o) => Results.Json(new ErrorResponse(o.Error!), statusCode: o.Status);

var api = app.MapGroup("/api/enrolments").WithTags("Enrolments").RequireAuthorization();

api.MapPost("/", async (CreateEnrolmentRequest req, EnrolmentService svc, CancellationToken ct) =>
{
    var r = await svc.CreateAsync(req, ct);
    return r.Ok ? Results.Created($"/api/enrolments/{r.Value!.Id}", r.Value) : Fail(r);
})
.WithSummary("Create an enrolment (reserves seats in Service B)")
.Produces<Enrolment>(201).Produces<ErrorResponse>(400).Produces(401)
.Produces<ErrorResponse>(409).Produces<ErrorResponse>(503);

api.MapGet("/", async (EnrolmentService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct)))
.WithSummary("List all enrolments")
.Produces<List<Enrolment>>(200).Produces(401);

api.MapGet("/{id}", async (string id, EnrolmentService svc, CancellationToken ct) =>
{
    var r = await svc.GetAsync(id, ct);
    return r.Ok ? Results.Ok(r.Value) : Fail(r);
})
.WithSummary("Get an enrolment by ID")
.Produces<Enrolment>(200).Produces(401).Produces<ErrorResponse>(404);

api.MapPut("/{id}", async (string id, UpdateEnrolmentRequest req, EnrolmentService svc, CancellationToken ct) =>
{
    var r = await svc.UpdateAsync(id, req, ct);
    return r.Ok ? Results.Ok(r.Value) : Fail(r);
})
.WithSummary("Change the seat count (adjusts the reservation in Service B) - admin only")
.RequireAuthorization(SecurityExtensions.AdminPolicy)
.Produces<Enrolment>(200).Produces<ErrorResponse>(400).Produces(401).Produces(403)
.Produces<ErrorResponse>(404).Produces<ErrorResponse>(409).Produces<ErrorResponse>(503);

api.MapDelete("/{id}", async (string id, EnrolmentService svc, CancellationToken ct) =>
{
    var r = await svc.CancelAsync(id, ct);
    return r.Ok ? Results.NoContent() : Fail(r);
})
.WithSummary("Cancel an enrolment (releases seats in Service B) - admin only")
.RequireAuthorization(SecurityExtensions.AdminPolicy)
.Produces(204).Produces(401).Produces(403)
.Produces<ErrorResponse>(404).Produces<ErrorResponse>(409).Produces<ErrorResponse>(503);

app.MapPost("/admin/reset", async (EnrolmentService svc, CancellationToken ct) =>
{
    var r = await svc.ResetAsync(ct);
    return r.Ok ? Results.Ok(new { message = "Reset to initial data" }) : Fail(r);
})
.WithTags("Admin")
.WithSummary("Reset Service B capacity and clear all enrolments - admin only")
.RequireAuthorization(SecurityExtensions.AdminPolicy)
.Produces(200).Produces(401).Produces(403).Produces<ErrorResponse>(503);

// WebSocket endpoint. RequireAuthorization() makes the JWT check run on the HTTP handshake,
// so a missing/invalid token gets 401 before any upgrade happens.
app.MapGet("/ws", async (HttpContext ctx, SubscriptionHub hub) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest)
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        await ctx.Response.WriteAsJsonAsync(new ErrorResponse("This endpoint requires a WebSocket upgrade request"));
        return;
    }

    using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
    await hub.HandleAsync(socket, ctx.RequestAborted);
})
.RequireAuthorization()
.ExcludeFromDescription();

app.Run();

public class ExampleSchemaFilter : ISchemaFilter
{
    public void Apply(OpenApiSchema schema, SchemaFilterContext ctx)
    {
        if (ctx.Type == typeof(CreateEnrolmentRequest))
            schema.Example = new OpenApiObject
            {
                ["teamId"] = new OpenApiString("TEAM-01"),
                ["resourceId"] = new OpenApiString("4084-R1"),
                ["seats"] = new OpenApiInteger(3)
            };
        else if (ctx.Type == typeof(UpdateEnrolmentRequest))
            schema.Example = new OpenApiObject { ["seats"] = new OpenApiInteger(4) };
        else if (ctx.Type == typeof(Enrolment))
            schema.Example = new OpenApiObject
            {
                ["id"] = new OpenApiString("ENR-1"),
                ["teamId"] = new OpenApiString("TEAM-01"),
                ["resourceId"] = new OpenApiString("4084-R1"),
                ["seats"] = new OpenApiInteger(3),
                ["status"] = new OpenApiString("Active"),
                ["createdAt"] = new OpenApiString("2026-12-20T12:00:00Z"),
                ["updatedAt"] = new OpenApiNull()
            };
        else if (ctx.Type == typeof(ErrorResponse))
            schema.Example = new OpenApiObject
            {
                ["error"] = new OpenApiString("seats must be between 1 and 5")
            };
    }
}

public partial class Program { }
