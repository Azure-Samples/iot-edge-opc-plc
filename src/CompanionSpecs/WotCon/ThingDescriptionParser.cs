// Copyright (c) OPC Foundation and contributors. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace OpcPlc.CompanionSpecs.WotCon;

using Microsoft.Extensions.Logging;
using Opc.Ua;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

/// <summary>
/// Metadata extracted from a W3C Thing Description JSON-LD document.
/// </summary>
internal sealed class ThingDescriptionInfo
{
    public string Name { get; set; }

    /// <summary>
    /// TD's top-level <c>base</c> URI (W3C WoT TD 1.1 §5.3.1.1), verbatim. Relative form
    /// <c>href</c>s resolve against it. Also treated as the asset's endpoint hint: surfaced on
    /// <c>IWoTAssetType.AssetEndpoint</c> and listed by <c>DiscoverAssets</c>
    /// (OPC 10100-1 §6.3.4 / §6.3.8). <c>null</c> when the TD omits <c>base</c> or when it is
    /// not a JSON string (see <see cref="HasInvalidBase"/>); per OPC 10100-1 §6.3.8
    /// <c>AssetEndpoint</c> is Optional, so a missing <c>base</c> simply leaves the asset out of
    /// <c>DiscoverAssets</c>. Blank values are kept so the binding validator can reject them.
    /// </summary>
    public string Base { get; set; }

    /// <summary>True when the TD declares <c>base</c> with a value that is not a JSON string.</summary>
    public bool HasInvalidBase { get; set; }

    public Dictionary<string, ThingPropertyInfo> Properties { get; set; } = new();

    public Dictionary<string, ThingActionInfo> Actions { get; set; } = new();

    /// <summary>
    /// Form <c>href</c>s of every property, action and event plus the optional Thing-level
    /// <c>forms</c>, in document order. Consumed by the WoT-Con binding validator, which
    /// derives each form's protocol from its URI scheme.
    /// </summary>
    public List<ThingFormsInfo> Forms { get; set; } = new();
}

/// <summary>
/// The <c>forms</c> of one interaction affordance (or of the Thing itself), reduced to what
/// binding validation needs.
/// </summary>
internal sealed class ThingFormsInfo
{
    /// <summary>
    /// Location in the TD used in diagnostics, e.g. <c>properties/temperature</c>,
    /// <c>actions/reset</c>, <c>events/overheated</c>, or <c>forms</c> for Thing-level forms.
    /// </summary>
    public string Path { get; set; }

    /// <summary>
    /// False when the affordance is not a JSON object or its <c>forms</c> member is missing,
    /// not an array, or empty (W3C WoT TD 1.1 makes <c>forms</c> mandatory, <c>minItems: 1</c>).
    /// Thing-level <c>forms</c> are optional, but when present they follow the same rule.
    /// </summary>
    public bool HasForms { get; set; }

    /// <summary>One entry per form; <c>null</c> when the form is not an object with a string <c>href</c>.</summary>
    public List<string> Hrefs { get; set; } = new();
}

/// <summary>
/// Single action entry inside a <see cref="ThingDescriptionInfo"/>. Maps onto an
/// OPC UA Method per OPC 10100-1 §6.3.9.
/// </summary>
internal sealed class ThingActionInfo
{
    /// <summary>Key of the action in the TD <c>actions</c> map.</summary>
    public string Name { get; set; }

    /// <summary>
    /// Name part of <c>uav:BrowseName</c> (or <c>uav:browseName</c>), or <see cref="Name"/> when
    /// the TD omits both. A namespace prefix in the TD is dropped because the server chooses the
    /// namespace.
    /// </summary>
    public string BrowseName { get; set; }

    /// <summary>TD <c>title</c>, or <see cref="Name"/> when the TD omits it. Maps to the Method DisplayName.</summary>
    public string Title { get; set; }

    public string Description { get; set; }

    /// <summary>Arguments derived from the TD action's <c>input</c> JSON Schema. Empty when there is no input.</summary>
    public List<ThingArgumentInfo> Input { get; set; } = new();

    /// <summary>TD <c>input.title</c>. Maps to the Description of the <c>InputArguments</c> Property.</summary>
    public string InputTitle { get; set; }

    /// <summary>Arguments derived from the TD action's <c>output</c> JSON Schema. Empty when there is no output.</summary>
    public List<ThingArgumentInfo> Output { get; set; } = new();

    /// <summary>TD <c>output.title</c>. Maps to the Description of the <c>OutputArguments</c> Property.</summary>
    public string OutputTitle { get; set; }
}

/// <summary>
/// One input or output argument derived from a TD action's <c>input</c> / <c>output</c>
/// JSON Schema. Carries the same primitive shape vocabulary as <see cref="ThingPropertyInfo"/>
/// (type / format / itemsType) so the property-side type mapping can be reused.
/// </summary>
internal sealed class ThingArgumentInfo
{
    public string Name { get; set; }

    /// <summary>JSON Schema primitive type ("string", "number", "integer", "boolean", "array").</summary>
    public string Type { get; set; }

    /// <summary>Optional JSON Schema format hint, e.g. "date-time" for ISO-8601 timestamps.</summary>
    public string Format { get; set; }

    public string Description { get; set; }

    /// <summary>For TD <c>type: "array"</c>, the JSON type of the element from <c>items.type</c>.</summary>
    public string ItemsType { get; set; }
}

/// <summary>
/// Single property entry inside a <see cref="ThingDescriptionInfo"/>.
/// </summary>
internal sealed class ThingPropertyInfo
{
    public string Name { get; set; }

    /// <summary>JSON Schema primitive type ("string", "number", "integer", "boolean", "array", "object").</summary>
    public string Type { get; set; }

    /// <summary>Optional JSON Schema format hint, e.g. "date-time" for ISO-8601 timestamps.</summary>
    public string Format { get; set; }

    public string Description { get; set; }

    /// <summary>TD <c>unit</c> field — surfaces as an OPC UA <c>EngineeringUnits</c> property.</summary>
    public string Unit { get; set; }

    /// <summary>True when TD declares <c>readOnly: true</c> — maps to <c>AccessLevel.CurrentRead</c> only.</summary>
    public bool ReadOnly { get; set; }

    /// <summary>True when TD declares <c>writeOnly: true</c> — maps to <c>AccessLevel.CurrentWrite</c> only.</summary>
    public bool WriteOnly { get; set; }

    /// <summary>TD <c>observable</c> field (defaults to <c>true</c> per WoT spec).</summary>
    public bool Observable { get; set; } = true;

    /// <summary>For TD <c>type: "array"</c>, the JSON type of the element from <c>items.type</c>.</summary>
    public string ItemsType { get; set; }
}

/// <summary>
/// Pure helpers for parsing W3C Thing Description JSON-LD documents and mapping their
/// primitive JSON types onto OPC UA built-in data types.
/// </summary>
internal static class ThingDescriptionParser
{
    /// <summary>
    /// Parses a Thing Description JSON-LD document and extracts the asset name plus its
    /// declared <c>properties</c>. Returns <c>null</c> when the payload is well-formed JSON
    /// but is missing a non-empty <c>title</c>; lets <see cref="JsonException"/> propagate
    /// so callers can distinguish malformed JSON (<c>Bad_DecodingError</c>) from semantic
    /// failure (<c>Bad_InvalidArgument</c>).
    /// </summary>
    public static ThingDescriptionInfo Parse(string json, ILogger logger = null)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("title", out var titleElement) || titleElement.ValueKind != JsonValueKind.String)
        {
            logger?.LogWarning("[WotCon] Thing Description missing 'title' field");
            return null;
        }

        var assetName = titleElement.GetString();
        if (string.IsNullOrWhiteSpace(assetName))
        {
            logger?.LogWarning("[WotCon] Thing Description title is empty");
            return null;
        }

        string baseUri = null;
        bool hasInvalidBase = false;
        if (root.TryGetProperty("base", out var baseElement))
        {
            if (baseElement.ValueKind == JsonValueKind.String)
            {
                baseUri = baseElement.GetString();
            }
            else
            {
                hasInvalidBase = true;
            }
        }

        var properties = new Dictionary<string, ThingPropertyInfo>();

        if (root.TryGetProperty("properties", out var propertiesElement) && propertiesElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in propertiesElement.EnumerateObject())
            {
                var propName = prop.Name;
                var propValue = prop.Value;

                if (propValue.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var propertyInfo = new ThingPropertyInfo { Name = propName };

                if (propValue.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String)
                {
                    propertyInfo.Type = typeElement.GetString();
                }

                if (propValue.TryGetProperty("format", out var formatElement) && formatElement.ValueKind == JsonValueKind.String)
                {
                    propertyInfo.Format = formatElement.GetString();
                }

                if (propValue.TryGetProperty("description", out var descElement) && descElement.ValueKind == JsonValueKind.String)
                {
                    propertyInfo.Description = descElement.GetString();
                }

                if (propValue.TryGetProperty("unit", out var unitElement) && unitElement.ValueKind == JsonValueKind.String)
                {
                    propertyInfo.Unit = unitElement.GetString();
                }

                if (propValue.TryGetProperty("readOnly", out var roElement) && roElement.ValueKind == JsonValueKind.True)
                {
                    propertyInfo.ReadOnly = true;
                }

                if (propValue.TryGetProperty("writeOnly", out var woElement) && woElement.ValueKind == JsonValueKind.True)
                {
                    propertyInfo.WriteOnly = true;
                }

                // TD "observable" defaults to true; only flip it off when the payload explicitly says false.
                if (propValue.TryGetProperty("observable", out var obsElement) && obsElement.ValueKind == JsonValueKind.False)
                {
                    propertyInfo.Observable = false;
                }

                if (propValue.TryGetProperty("items", out var itemsElement) &&
                    itemsElement.ValueKind == JsonValueKind.Object &&
                    itemsElement.TryGetProperty("type", out var itemsTypeElement) &&
                    itemsTypeElement.ValueKind == JsonValueKind.String)
                {
                    propertyInfo.ItemsType = itemsTypeElement.GetString();
                }

                properties[propName] = propertyInfo;
            }
        }

        var actions = new Dictionary<string, ThingActionInfo>();

        if (root.TryGetProperty("actions", out var actionsElement) && actionsElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var act in actionsElement.EnumerateObject())
            {
                var actionName = act.Name;
                var actionValue = act.Value;

                if (actionValue.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var actionInfo = new ThingActionInfo
                {
                    Name = actionName,
                    BrowseName = GetBrowseNameText(GetNonBlankString(actionValue, "uav:BrowseName"))
                        ?? GetBrowseNameText(GetNonBlankString(actionValue, "uav:browseName"))
                        ?? actionName,
                    Title = GetNonBlankString(actionValue, "title") ?? actionName,
                };

                if (actionValue.TryGetProperty("description", out var actDescElement) && actDescElement.ValueKind == JsonValueKind.String)
                {
                    actionInfo.Description = actDescElement.GetString();
                }

                if (actionValue.TryGetProperty("input", out var inputElement) && inputElement.ValueKind == JsonValueKind.Object)
                {
                    actionInfo.Input = SchemaToArguments(inputElement);
                    actionInfo.InputTitle = GetNonBlankString(inputElement, "title");
                }

                if (actionValue.TryGetProperty("output", out var outputElement) && outputElement.ValueKind == JsonValueKind.Object)
                {
                    actionInfo.Output = SchemaToArguments(outputElement);
                    actionInfo.OutputTitle = GetNonBlankString(outputElement, "title");
                }

                actions[actionName] = actionInfo;
            }
        }

        var forms = new List<ThingFormsInfo>();
        CollectAffordanceForms(root, "properties", forms);
        CollectAffordanceForms(root, "actions", forms);
        CollectAffordanceForms(root, "events", forms);

        // Thing-level forms (readallproperties etc.) are optional; when present they must be a
        // non-empty array like affordance forms (TD 1.1 minItems: 1).
        if (root.TryGetProperty("forms", out var thingFormsElement))
        {
            forms.Add(ParseForms("forms", thingFormsElement));
        }

        return new ThingDescriptionInfo
        {
            Name = assetName,
            Base = baseUri,
            HasInvalidBase = hasInvalidBase,
            Properties = properties,
            Actions = actions,
            Forms = forms,
        };
    }

    private static string GetNonBlankString(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value) &&
               value.ValueKind == JsonValueKind.String &&
               !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()
            : null;
    }

    /// <summary>
    /// Returns the name part of a QualifiedName string: <c>Name</c>,
    /// <c>1:Name</c> or <c>nsu=uri;Name</c>. Returns <c>null</c> when there is no name part.
    /// </summary>
    private static string GetBrowseNameText(string qualifiedName)
    {
        if (qualifiedName == null)
        {
            return null;
        }

        string name = qualifiedName;
        if (qualifiedName.StartsWith("nsu=", StringComparison.Ordinal))
        {
            int separator = qualifiedName.IndexOf(';', StringComparison.Ordinal);
            name = separator < 0 ? null : qualifiedName[(separator + 1)..];
        }
        else
        {
            // Only a numeric prefix is a namespace index; other colons belong to the name.
            int separator = qualifiedName.IndexOf(':', StringComparison.Ordinal);
            if (separator > 0 && ushort.TryParse(
                qualifiedName.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                name = qualifiedName[(separator + 1)..];
            }
        }

        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private static void CollectAffordanceForms(JsonElement root, string section, List<ThingFormsInfo> forms)
    {
        if (!root.TryGetProperty(section, out var sectionElement) || sectionElement.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var affordance in sectionElement.EnumerateObject())
        {
            var path = section + "/" + affordance.Name;
            if (affordance.Value.ValueKind != JsonValueKind.Object ||
                !affordance.Value.TryGetProperty("forms", out var formsElement))
            {
                forms.Add(new ThingFormsInfo { Path = path, HasForms = false });
                continue;
            }

            forms.Add(ParseForms(path, formsElement));
        }
    }

    private static ThingFormsInfo ParseForms(string path, JsonElement formsElement)
    {
        var info = new ThingFormsInfo { Path = path };
        if (formsElement.ValueKind != JsonValueKind.Array)
        {
            return info;
        }

        foreach (var form in formsElement.EnumerateArray())
        {
            info.Hrefs.Add(
                form.ValueKind == JsonValueKind.Object &&
                form.TryGetProperty("href", out var hrefElement) &&
                hrefElement.ValueKind == JsonValueKind.String
                    ? hrefElement.GetString()
                    : null);
        }

        info.HasForms = info.Hrefs.Count > 0;
        return info;
    }

    /// <summary>
    /// Flattens a TD action <c>input</c> or <c>output</c> JSON Schema into a list of
    /// argument descriptors. Two shapes are recognised today (per OPC 10100-1 §6.3.9):
    /// <list type="bullet">
    /// <item><description>A JSON Schema <c>object</c> with <c>properties</c> — one argument
    /// per property, keyed by the property name.</description></item>
    /// <item><description>A top-level primitive schema (e.g. <c>{ "type": "integer" }</c>) —
    /// becomes a single argument named <c>value</c>.</description></item>
    /// </list>
    /// Nested object / structured types defer to the structured-types plan item.
    /// </summary>
    private static List<ThingArgumentInfo> SchemaToArguments(JsonElement schema)
    {
        var args = new List<ThingArgumentInfo>();

        var schemaType = schema.TryGetProperty("type", out var schemaTypeElement) &&
                         schemaTypeElement.ValueKind == JsonValueKind.String
            ? schemaTypeElement.GetString()
            : null;

        if (string.Equals(schemaType, "object", System.StringComparison.Ordinal) &&
            schema.TryGetProperty("properties", out var propsElement) &&
            propsElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in propsElement.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                args.Add(SchemaToArgument(prop.Name, prop.Value));
            }

            return args;
        }

        // Top-level primitive (or unknown) schema — surface a single "value" argument.
        if (!string.IsNullOrEmpty(schemaType))
        {
            args.Add(SchemaToArgument("value", schema));
        }

        return args;
    }

    private static ThingArgumentInfo SchemaToArgument(string name, JsonElement schema)
    {
        var arg = new ThingArgumentInfo { Name = name };

        if (schema.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String)
        {
            arg.Type = typeElement.GetString();
        }

        if (schema.TryGetProperty("format", out var formatElement) && formatElement.ValueKind == JsonValueKind.String)
        {
            arg.Format = formatElement.GetString();
        }

        if (schema.TryGetProperty("description", out var descElement) && descElement.ValueKind == JsonValueKind.String)
        {
            arg.Description = descElement.GetString();
        }

        if (schema.TryGetProperty("items", out var itemsElement) &&
            itemsElement.ValueKind == JsonValueKind.Object &&
            itemsElement.TryGetProperty("type", out var itemsTypeElement) &&
            itemsTypeElement.ValueKind == JsonValueKind.String)
        {
            arg.ItemsType = itemsTypeElement.GetString();
        }

        return arg;
    }

    /// <summary>
    /// Maps the W3C WoT primitive JSON type names onto OPC UA built-in data types. Anything
    /// unrecognised (including <c>object</c> and <c>array</c>) currently falls back to
    /// <see cref="DataTypeIds.String"/> until structured-type support lands.
    /// </summary>
    public static NodeId GetBuiltInTypeFromJson(string jsonType)
    {
        return jsonType?.ToLowerInvariant() switch
        {
            "number" => DataTypeIds.Double,
            "integer" => DataTypeIds.Int64,
            "boolean" => DataTypeIds.Boolean,
            "string" => DataTypeIds.String,
            _ => DataTypeIds.String,
        };
    }

    /// <summary>
    /// Resolves an OPC UA (DataType, ValueRank) pair for a TD property. Honours <c>type: "array"</c>
    /// (one-dimensional, element type from <c>items.type</c>) and <c>type: "string", format: "date-time"</c>
    /// (mapped to <see cref="DataTypeIds.DateTime"/>). Everything else falls through to
    /// <see cref="GetBuiltInTypeFromJson"/> at scalar rank.
    /// </summary>
    public static (NodeId DataType, int ValueRank) GetUaType(ThingPropertyInfo property)
    {
        var jsonType = property?.Type?.ToLowerInvariant();

        if (string.Equals(jsonType, "array", System.StringComparison.Ordinal))
        {
            return (GetBuiltInTypeFromJson(property?.ItemsType), ValueRanks.OneDimension);
        }

        if (string.Equals(jsonType, "string", System.StringComparison.Ordinal) &&
            string.Equals(property?.Format, "date-time", System.StringComparison.OrdinalIgnoreCase))
        {
            return (DataTypeIds.DateTime, ValueRanks.Scalar);
        }

        return (GetBuiltInTypeFromJson(jsonType), ValueRanks.Scalar);
    }

    /// <summary>
    /// Resolves an OPC UA (DataType, ValueRank) pair for a TD action argument. Same vocabulary
    /// as <see cref="GetUaType(ThingPropertyInfo)"/>; kept as a separate overload so the two
    /// info DTOs stay decoupled.
    /// </summary>
    public static (NodeId DataType, int ValueRank) GetUaType(ThingArgumentInfo argument)
    {
        var jsonType = argument?.Type?.ToLowerInvariant();

        if (string.Equals(jsonType, "array", System.StringComparison.Ordinal))
        {
            return (GetBuiltInTypeFromJson(argument?.ItemsType), ValueRanks.OneDimension);
        }

        if (string.Equals(jsonType, "string", System.StringComparison.Ordinal) &&
            string.Equals(argument?.Format, "date-time", System.StringComparison.OrdinalIgnoreCase))
        {
            return (DataTypeIds.DateTime, ValueRanks.Scalar);
        }

        return (GetBuiltInTypeFromJson(jsonType), ValueRanks.Scalar);
    }
}
