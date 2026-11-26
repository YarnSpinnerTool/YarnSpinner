// Copyright Yarn Spinner Pty Ltd
// Licensed under the MIT License. See LICENSE.md in project root for license information.

#nullable enable

namespace Yarn.Analyser;

using System;
using System.Linq;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Yarn.Shared;

/// <summary>
/// Collection of extensions and convenience methods for the source generator and analyser
/// </summary>
public static class GeneratorExtensions
{

    /// <summary>
    /// gets the relative path of the file from the project root.
    /// </summary>
    /// <remarks>
    /// is based on: https://stackoverflow.com/questions/275689/how-to-get-relative-path-from-absolute-path
    /// only exists because we can't use System.IO.Path.GetRelativePath due to dotnet differences
    /// </remarks>
    /// <param name="projectRoot">path to the project root</param>
    /// <param name="SourceFileName">the path to the file</param>
    /// <returns>the relative path</returns>
    /// <exception cref="ArgumentNullException">if they aren't paths or can't be rooted to one another</exception>
    public static string GetRelativePath(string projectRoot, string SourceFileName)
    {
        if (string.IsNullOrEmpty(projectRoot))
        {
            throw new ArgumentNullException("root is null");
        }
        if (string.IsNullOrEmpty(SourceFileName))
        {
            throw new ArgumentNullException("absolute is null");
        }

        Uri from = new Uri(projectRoot);
        Uri to = new Uri(SourceFileName);

        if (from.Scheme != to.Scheme)
        {
            return SourceFileName;
        }

        Uri relativeUri = from.MakeRelativeUri(to);
        string relativePath = Uri.UnescapeDataString(relativeUri.ToString());

        if (to.Scheme.Equals("file", StringComparison.InvariantCultureIgnoreCase))
        {
            relativePath = relativePath.Replace(System.IO.Path.AltDirectorySeparatorChar, System.IO.Path.DirectorySeparatorChar);
        }

        return relativePath;
    }

    /// <inheritdoc cref="ToSerializableAction{T}(Shared.Action, Location, string?, HashSet{string}?, HashSet{string}?, DocumentationPayload?)"/>
    public static DefinitionsFile.Command ToSerializableCommand(this Yarn.Shared.Action action, Location location, string? projectRoot, HashSet<string>? highSeverityDiagnosticCodes, HashSet<string>? lowSeverityDiagnosticCodes, DocumentationPayload? payload)
    {
        return ToSerializableAction<DefinitionsFile.Command>(action, location, projectRoot, highSeverityDiagnosticCodes, lowSeverityDiagnosticCodes, payload);
    }

    /// <inheritdoc cref="ToSerializableAction{T}(Shared.Action, Location, string?, HashSet{string}?, HashSet{string}?, DocumentationPayload?)"/>
    public static DefinitionsFile.Function ToSerializableFunction(this Yarn.Shared.Action action, Location location, string? projectRoot, HashSet<string>? highSeverityDiagnosticCodes, HashSet<string>? lowSeverityDiagnosticCodes, DocumentationPayload? payload)
    {
        var function = ToSerializableAction<DefinitionsFile.Function>(action, location, projectRoot, highSeverityDiagnosticCodes, lowSeverityDiagnosticCodes, payload);

        var retvrn = new Dictionary<string, string>();
        switch (action.Return)
        {
            case ReturnType.String:
            case ReturnType.AsyncString:
                retvrn["type"] = "string";
                break;

            case ReturnType.Number:
            case ReturnType.AsyncNumber:
                retvrn["type"] = "number";
                break;

            case ReturnType.Boolean:
            case ReturnType.AsyncBoolean:
                retvrn["type"] = "bool";
                break;
        }

        if (payload?.retvrn != null)
        {
            retvrn["description"] = payload.retvrn;
        }

        function.Return = new()
        {
            Description = payload?.retvrn,
            Type = action.Return switch
            {
                ReturnType.String => DefinitionsFile.Type.String,
                ReturnType.AsyncString => DefinitionsFile.Type.String,
                ReturnType.Number => DefinitionsFile.Type.Number,
                ReturnType.AsyncNumber => DefinitionsFile.Type.Number,
                ReturnType.Boolean => DefinitionsFile.Type.Bool,
                ReturnType.AsyncBoolean => DefinitionsFile.Type.Bool,
                _ => DefinitionsFile.Type.Unknown,
            },

        };

        return function;
    }

    /// <summary>
    /// Converts the action into a serializable format suitable for saving into the ysls file
    /// </summary>
    /// <param name="action">the action to convert into a model object</param>
    /// <param name="location">where the action lives</param>
    /// <param name="projectRoot">the root of the project, necessary for determining the relative location so we don't end up encoding whole paths which breaks when different people check in the ysls</param>
    /// <param name="highSeverityDiagnosticCodes">The collection of high severity diagnostic codes, if this isn't empty the action is flagged as having errors</param>
    /// <param name="lowSeverityDiagnosticCodes">The collection of low severity diagnostic codes</param>
    /// <param name="payload">The associated documentation for this action</param>
    /// <returns>The string form of the json of this action</returns>
    private static T ToSerializableAction<T>(Yarn.Shared.Action action, Location location, string? projectRoot, HashSet<string>? highSeverityDiagnosticCodes, HashSet<string>? lowSeverityDiagnosticCodes, DocumentationPayload? payload) where T : DefinitionsFile.Action, new()
    {
        var result = new T();

        var span = location.GetLineSpan();

        var relativePath = span.Path;
        if (projectRoot != null)
        {
            relativePath = GeneratorExtensions.GetRelativePath(projectRoot, relativePath);
        }

        result.YarnName = action.Name;
        result.DefinitionName = action.MethodName;
        result.FileName = relativePath;
        result.Language = "csharp";
        result.Async = action.IsAsync;

        result.ContainsErrors = highSeverityDiagnosticCodes?.Count > 0;

        // regardless we also log all the diag codes just in case that is useful to the editor
        result.ErrorCodes = highSeverityDiagnosticCodes?.Union(lowSeverityDiagnosticCodes).ToList();

        result.Location = new()
        {
            Start = new()
            {
                Line = span.StartLinePosition.Line,
                Character = span.StartLinePosition.Character,
            },
            End = new()
            {
                Line = span.EndLinePosition.Line,
                Character = span.EndLinePosition.Character,
            },
        };


        if (action.IsInstance)
        {
            result.Parameters.Add(new()
            {
                Name = "target",
                Type = DefinitionsFile.Type.Instance,
                Subtype = action.containingTypeShortName,
                IsParamsArray = false,
            });
        }

        foreach (var p in action.Parameters.Where(p => p is not UnknownParameter && p is not TokenParameter))
        {

            var paramObject = new DefinitionsFile.Parameter()
            {
                Name = p.Name,
                // there is a quirk/oversight here
                // if the default value is null it will be captured as null exactly, which is what we want
                // but the ysls schema needs it to be a string
                // this feels like an oversight we'd need to fix
                DefaultValue = p.HasDefaultValue ? p.DefaultValueDisplay : null,
                IsParamsArray = p.IsArray,

                Type = p switch
                {
                    BasicParameter b => b.SpecialType switch
                    {
                        YarnSpecialType.Boolean => DefinitionsFile.Type.Bool,
                        YarnSpecialType.SByte => DefinitionsFile.Type.Number,
                        YarnSpecialType.Byte => DefinitionsFile.Type.Number,
                        YarnSpecialType.Int16 => DefinitionsFile.Type.Number,
                        YarnSpecialType.UInt16 => DefinitionsFile.Type.Number,
                        YarnSpecialType.Int32 => DefinitionsFile.Type.Number,
                        YarnSpecialType.UInt32 => DefinitionsFile.Type.Number,
                        YarnSpecialType.Int64 => DefinitionsFile.Type.Number,
                        YarnSpecialType.UInt64 => DefinitionsFile.Type.Number,
                        YarnSpecialType.Decimal => DefinitionsFile.Type.Number,
                        YarnSpecialType.Single => DefinitionsFile.Type.Number,
                        YarnSpecialType.Double => DefinitionsFile.Type.Number,
                        YarnSpecialType.String => DefinitionsFile.Type.String,
                        _ => DefinitionsFile.Type.Unknown,
                    },
                    EnumParameter => DefinitionsFile.Type.Enum,
                    GameObjectParameter => DefinitionsFile.Type.Instance,
                    ComponentParameter => DefinitionsFile.Type.Instance,
                    ConverterParameter => DefinitionsFile.Type.Instance,
                    _ => DefinitionsFile.Type.Unknown,
                },

                Subtype = p switch
                {
                    EnumParameter e => e.EnumTypeName,
                    GameObjectParameter g => g.NamedType.shortType,
                    ComponentParameter gp => gp.NamedType.shortType,
                    ConverterParameter cp => cp.Converter.FullyQualifiedTypeName,
                    _ => null
                }
            };

            // there are two special cases, if we are node or enum attributed
            // this does mean you can override the type
            // but that is on you, don't do that
            if (p.AttributedEnumSubtype != null)
            {
                paramObject.Type = DefinitionsFile.Type.Enum;
                paramObject.Subtype = p.AttributedEnumSubtype;

            }

            if (p.IsNodeAttributed)
            {
                paramObject.Type = DefinitionsFile.Type.Node;
            }

            if (payload?.parameters?.TryGetValue(p.Name, out var description) == true)
            {
                paramObject.Documentation = description;
            }

            result.Parameters.Add(paramObject);
        }

        if (payload?.summary != null)
        {
            result.Documentation = payload.summary;
        }

        return result;
    }


}
