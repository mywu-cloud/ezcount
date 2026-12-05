using LittleLedger.Api;
using LittleLedger.Api.Sidecar;

var builder = WebApplication.CreateBuilder(args);
builder.AddSidecar(args);

var app = builder.Build();

app.UseSidecar();
app.MapHealthEndpoints();

app.Run();

/// <summary>Exposed so integration tests can host the API with WebApplicationFactory.</summary>
public partial class Program;
