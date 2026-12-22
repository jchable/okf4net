// SPDX-License-Identifier: LGPL-3.0-or-later
using OkfProducer.Core.CodeGraph;

namespace OkfProducer.CodeGraph.TreeSitter.Profiles;

internal static class TypeScriptProfile
{
    internal const string Language = "typescript";
    internal static readonly string[] TypeNodes =
    [
        "class_declaration", "abstract_class_declaration", "interface_declaration", "type_alias_declaration", "enum_declaration",
    ];
    internal static readonly string[] CallerNodes =
    [
        "function_declaration", "method_definition", "function_expression", "arrow_function", "generator_function",
    ];
    internal static readonly string[] ContainerNodes = [.. TypeNodes, .. CallerNodes];

    internal static readonly LanguageProfile Instance = new(
        Language: Language,
        GrammarName: Language,
        DeclarationQuery: """
            (class_declaration name: (type_identifier) @name) @decl
            (abstract_class_declaration name: (type_identifier) @name) @decl
            (interface_declaration name: (type_identifier) @name) @decl
            (type_alias_declaration name: (type_identifier) @name) @decl
            (enum_declaration name: (identifier) @name) @decl
            (function_declaration name: (identifier) @name) @decl
            (method_definition name: (property_identifier) @name) @decl
            """,
        CallQuery: """
            (call_expression function: (identifier) @callee)
            (call_expression function: (member_expression object: (this) property: (property_identifier) @this_member))
            """,
        DocCommentPrefix: "///",
        FileExtensions: [".ts"]);
}
