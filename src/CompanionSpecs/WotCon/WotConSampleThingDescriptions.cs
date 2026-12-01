// Copyright (c) OPC Foundation and contributors. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace OpcPlc.CompanionSpecs.WotCon;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Small, well-known sample Thing Descriptions, one per reachable mock binding.
/// <c>CreateAssetForEndpoint</c> (OPC 10100-1 §6.3.5) materializes the sample of the binding
/// selected by the endpoint's URI scheme, so the asset immediately exposes simulated
/// variables and its TD can be read back through the WoTFile. Every sample declares the same
/// affordances (<c>temperature</c>, <c>counter</c>, <c>enabled</c>, <c>reset</c>) with
/// relative form hrefs that resolve against the endpoint; only the protocol-specific form
/// terms differ.
/// </summary>
internal static class WotConSampleThingDescriptions
{
    public const string Simulator = """
        {
          "@context": "https://www.w3.org/2022/wot/td/v1.1",
          "title": "",
          "description": "OPC PLC simulator sample Thing. All values are simulated.",
          "securityDefinitions": { "nosec_sc": { "scheme": "nosec" } },
          "security": "nosec_sc",
          "base": "",
          "properties": {
            "temperature": {
              "type": "number",
              "unit": "Cel",
              "readOnly": true,
              "forms": [{ "href": "properties/temperature", "op": ["readproperty", "observeproperty"] }]
            },
            "counter": {
              "type": "integer",
              "readOnly": true,
              "forms": [{ "href": "properties/counter", "op": ["readproperty", "observeproperty"] }]
            },
            "enabled": {
              "type": "boolean",
              "forms": [{ "href": "properties/enabled", "op": ["readproperty", "writeproperty", "observeproperty"] }]
            }
          },
          "actions": {
            "reset": {
              "description": "Resets the counter.",
              "forms": [{ "href": "actions/reset", "op": "invokeaction" }]
            }
          }
        }
        """;

    public const string Modbus = """
        {
          "@context": ["https://www.w3.org/2022/wot/td/v1.1", { "modv": "https://www.w3.org/2019/wot/modbus#" }],
          "title": "",
          "description": "OPC PLC Modbus TCP sample Thing. All values are simulated.",
          "securityDefinitions": { "nosec_sc": { "scheme": "nosec" } },
          "security": "nosec_sc",
          "base": "",
          "properties": {
            "temperature": {
              "type": "number",
              "unit": "Cel",
              "readOnly": true,
              "forms": [{
                "href": "0?quantity=2",
                "op": ["readproperty", "observeproperty"],
                "modv:entity": "HoldingRegister",
                "modv:type": "xsd:float",
                "modv:pollingTime": 1000
              }]
            },
            "counter": {
              "type": "integer",
              "readOnly": true,
              "forms": [{
                "href": "2?quantity=1",
                "op": ["readproperty", "observeproperty"],
                "modv:entity": "HoldingRegister",
                "modv:type": "xsd:unsignedShort",
                "modv:pollingTime": 1000
              }]
            },
            "enabled": {
              "type": "boolean",
              "forms": [{
                "href": "0?quantity=1",
                "op": ["readproperty", "writeproperty", "observeproperty"],
                "modv:entity": "Coil",
                "modv:pollingTime": 1000
              }]
            }
          },
          "actions": {
            "reset": {
              "description": "Resets the counter.",
              "forms": [{ "href": "1?quantity=1", "op": "invokeaction", "modv:entity": "Coil" }]
            }
          }
        }
        """;

    public const string Http = """
        {
          "@context": ["https://www.w3.org/2022/wot/td/v1.1", { "htv": "http://www.w3.org/2011/http#" }],
          "title": "",
          "description": "OPC PLC HTTP sample Thing. All values are simulated.",
          "securityDefinitions": { "nosec_sc": { "scheme": "nosec" } },
          "security": "nosec_sc",
          "base": "",
          "properties": {
            "temperature": {
              "type": "number",
              "unit": "Cel",
              "readOnly": true,
              "forms": [{ "href": "properties/temperature", "op": "readproperty", "htv:methodName": "GET" }]
            },
            "counter": {
              "type": "integer",
              "readOnly": true,
              "forms": [{ "href": "properties/counter", "op": "readproperty", "htv:methodName": "GET" }]
            },
            "enabled": {
              "type": "boolean",
              "forms": [
                { "href": "properties/enabled", "op": "readproperty", "htv:methodName": "GET" },
                { "href": "properties/enabled", "op": "writeproperty", "htv:methodName": "PUT" }
              ]
            }
          },
          "actions": {
            "reset": {
              "description": "Resets the counter.",
              "forms": [{ "href": "actions/reset", "op": "invokeaction", "htv:methodName": "POST" }]
            }
          }
        }
        """;

    public const string OpcUa = """
        {
          "@context": ["https://www.w3.org/2022/wot/td/v1.1", { "uav": "http://opcfoundation.org/UA/WoT-Binding/" }],
          "title": "",
          "description": "OPC PLC OPC UA sample Thing. All values are simulated.",
          "securityDefinitions": { "nosec_sc": { "scheme": "nosec" } },
          "security": "nosec_sc",
          "base": "",
          "properties": {
            "temperature": {
              "type": "number",
              "unit": "Cel",
              "readOnly": true,
              "forms": [{
                "href": "?id=nsu=http://opcfoundation.org/OpcPlc/Sample;s=Temperature",
                "op": ["readproperty", "observeproperty"]
              }]
            },
            "counter": {
              "type": "integer",
              "readOnly": true,
              "forms": [{
                "href": "?id=nsu=http://opcfoundation.org/OpcPlc/Sample;s=Counter",
                "op": ["readproperty", "observeproperty"]
              }]
            },
            "enabled": {
              "type": "boolean",
              "forms": [{
                "href": "?id=nsu=http://opcfoundation.org/OpcPlc/Sample;s=Enabled",
                "op": ["readproperty", "writeproperty", "observeproperty"]
              }]
            }
          },
          "actions": {
            "reset": {
              "description": "Resets the counter.",
              "forms": [{
                "href": "?id=nsu=http://opcfoundation.org/OpcPlc/Sample;s=Reset",
                "op": "invokeaction"
              }]
            }
          }
        }
        """;

    // Relaxed escaping keeps URIs such as modbus+tcp:// readable in the stored TD.
    private static readonly JsonSerializerOptions RenderOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Returns <paramref name="template"/> with its <c>title</c> and <c>base</c> replaced.
    /// </summary>
    public static string Render(string template, string title, string baseUri)
    {
        var root = JsonNode.Parse(template).AsObject();
        root["title"] = title;
        root["base"] = baseUri;
        return root.ToJsonString(RenderOptions);
    }
}
