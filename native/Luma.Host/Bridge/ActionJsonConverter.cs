using System.Text.Json;
using System.Text.Json.Serialization;
namespace Luma.Host.Bridge;

/// <summary>Optional means absent, not null. Reject nulls anywhere in an action's strict wire object.</summary>
internal sealed class ActionJsonConverter : JsonConverterFactory
{
    public override bool CanConvert(Type type)=>type==typeof(ActionDefinition)||type==typeof(ActionNode)||type==typeof(SavedTarget)||type==typeof(ActionEdge)||type==typeof(ActionViewport);
    public override JsonConverter CreateConverter(Type type,JsonSerializerOptions options)=>(JsonConverter)Activator.CreateInstance(typeof(Strict<>).MakeGenericType(type))!;
    private sealed class Strict<T> : JsonConverter<T>
    {
        public override bool HandleNull=>true;
        private static JsonSerializerOptions Without(JsonSerializerOptions options){var copy=new JsonSerializerOptions(options){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};for(var i=copy.Converters.Count-1;i>=0;i--)if(copy.Converters[i] is ActionJsonConverter)copy.Converters.RemoveAt(i);return copy;}
        public override T Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
        {
            using var document=JsonDocument.ParseValue(ref reader);Check(document.RootElement);
            return document.RootElement.Deserialize<T>(Without(options))??throw new JsonException("动作对象不能为空。");
        }
        private static void Check(JsonElement value)
        {
            if(value.ValueKind==JsonValueKind.Null)throw new JsonException("动作字段不能为 null。");
            if(value.ValueKind==JsonValueKind.Object)
            {
                var names=new HashSet<string>();
                foreach(var p in value.EnumerateObject()){if(!names.Add(p.Name))throw new JsonException("动作字段重复。");Check(p.Value);}
            }
            if(value.ValueKind==JsonValueKind.Array)foreach(var item in value.EnumerateArray())Check(item);
        }
        public override void Write(Utf8JsonWriter writer,T value,JsonSerializerOptions options)=>JsonSerializer.Serialize(writer,value,Without(options));
    }
}
