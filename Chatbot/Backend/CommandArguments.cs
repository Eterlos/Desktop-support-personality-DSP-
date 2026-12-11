using System.Text.Json;

namespace Dsp.Chatbot;

/// <summary>Validation of the schema subset used by DSP commands; not a full JSON Schema engine.</summary>
public static class CommandArguments
{
    public static void Validate(JsonElement arguments, JsonElement schema)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
            throw new ChatBackendException("Аргументы команды должны быть объектом.");
        if (schema.ValueKind != JsonValueKind.Object) throw new ChatBackendException("Некорректная схема команды.");
        if (schema.TryGetProperty("required", out var required))
            foreach (var name in required.EnumerateArray())
                if (!arguments.TryGetProperty(name.GetString()!, out _))
                    throw new ChatBackendException($"Обязательное поле: {name.GetString()}.");
        schema.TryGetProperty("properties", out var properties);
        var strict = schema.TryGetProperty("additionalProperties", out var extra) && extra.ValueKind == JsonValueKind.False;
        foreach (var argument in arguments.EnumerateObject())
        {
            if (properties.ValueKind != JsonValueKind.Object || !properties.TryGetProperty(argument.Name, out var property))
            { if (strict) throw new ChatBackendException($"Неизвестное поле: {argument.Name}."); continue; }
            if (property.TryGetProperty("type", out var type))
            {
                bool Matches(string? name) => name switch
                {
                    "string" => argument.Value.ValueKind == JsonValueKind.String,
                    "integer" => argument.Value.ValueKind == JsonValueKind.Number && argument.Value.TryGetInt64(out _),
                    "number" => argument.Value.ValueKind == JsonValueKind.Number,
                    "boolean" => argument.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    "object" => argument.Value.ValueKind == JsonValueKind.Object,
                    "array" => argument.Value.ValueKind == JsonValueKind.Array,
                    "null" => argument.Value.ValueKind == JsonValueKind.Null,
                    _ => false
                };
                var valid = type.ValueKind == JsonValueKind.Array
                    ? type.EnumerateArray().Any(option => Matches(option.GetString()))
                    : Matches(type.GetString());
                if (!valid) throw new ChatBackendException($"Неправильный тип поля {argument.Name}.");
            }
            if (argument.Value.ValueKind == JsonValueKind.Number)
            {
                if (!argument.Value.TryGetDecimal(out var number)) throw new ChatBackendException($"Число {argument.Name} слишком большое.");
                if ((property.TryGetProperty("minimum", out var min) && number < min.GetDecimal()) ||
                    (property.TryGetProperty("maximum", out var max) && number > max.GetDecimal()))
                    throw new ChatBackendException($"Значение поля {argument.Name} вне допустимого диапазона.");
            }
        }
    }
}
