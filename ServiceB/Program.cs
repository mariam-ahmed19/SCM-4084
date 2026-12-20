using ServiceB;
using ServiceB.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddGrpc();
builder.Services.AddGrpcReflection();
builder.Services.AddSingleton<CapacityStore>();

var app = builder.Build();
app.MapGrpcService<CapacityServiceImpl>();
app.MapGrpcReflectionService();
app.MapGet("/", () => "Service B (gRPC) is running");
app.Run();
