using System.Text.Json;
using LittleLedger.Core.Serialization;

namespace LittleLedger.Api.Infrastructure;

public static class JsonSetup
{
    public static void Configure(JsonSerializerOptions o) => LedgerJson.Configure(o);
}
