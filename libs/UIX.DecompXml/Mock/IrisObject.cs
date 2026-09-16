using System;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Iris.Asm;
using Microsoft.Iris.Asm.Models;
using Microsoft.Iris.Markup;
using System.Collections.Generic;
using System.Linq;

namespace Microsoft.Iris.DecompXml.Mock;

internal record IrisObject(object Object, TypeSchema Type)
{
    public static IrisObject Create(object objIn, TypeSchema type, DecompileContext context, MarkupTypeSchema parentSchema = null)
    {
        object obj = objIn;

        if (objIn is IrisObject irisObj)
        {
            return irisObj.Type is null
                ? (irisObj with { Type = type })
                : irisObj;
        }
        else if (objIn is null)
        {
            type ??= UIXTypes.MapIDToType(UIXTypeID.Null);
        }
        else if (objIn is ExpressionSyntax expr)
        {
            type ??= GuessExpressionReturnType(expr, context, parentSchema);
            return new(obj, type);
        }
        else if (objIn is SymbolReference { Origin: SymbolOrigin.Properties or SymbolOrigin.Locals } symRef)
        {
            while (type is null && parentSchema is not null)
            {
                type = parentSchema.InheritableSymbolsTable.FirstOrDefault(sr => sr.Name == symRef.Symbol)?.Type;
                parentSchema = parentSchema.MarkupTypeBase;
            }
        }

        if (objIn is Disassembler.RawConstantInfo constantInfo)
        {
            obj = constantInfo.Value;
            type ??= constantInfo.Type;
        }

        type ??= Disassembler.TryGuessTypeSchema(obj.GetType(), context.LoadResult);

        return new(obj, type);
    }

    private static TypeSchema GuessExpressionReturnType(ExpressionSyntax expr,
        DecompileContext ctx, MarkupTypeSchema parentSchema)
    {
        if (expr is ParenthesizedExpressionSyntax parenExpr)
            expr = parenExpr.Expression;

        if (expr is InvocationExpressionSyntax or MemberAccessExpressionSyntax)
        {
            try
            {
                var sourceExpr = expr;
                TypeSchema sourceType = null;

                Stack<ArgumentListSyntax> argumentLists = [];
                List<NameSyntax> names = [];

                while (sourceType is null)
                {
                    if (sourceExpr is NameSyntax innerNameExpr)
                    {
                        var sourceTypeName = QualifiedTypeName.Parse(innerNameExpr.ToString());
                        sourceType = ctx.GetImportedType(sourceTypeName);
                    }
                    else if (sourceExpr is CastExpressionSyntax innerCastExpr)
                    {
                        // Cast expressions explicitly specify the type
                        var sourceTypeName = QualifiedTypeName.Parse(innerCastExpr.Type.ToString());
                        sourceType = ctx.GetImportedType(sourceTypeName);
                    }
                    else if (sourceExpr is ThisExpressionSyntax)
                    {
                        sourceType = parentSchema;
                    }
                    
                    else if (sourceExpr is MemberAccessExpressionSyntax innerSourceExpr)
                    {
                        names.Add(innerSourceExpr.Name);
                        sourceExpr = innerSourceExpr.Expression;
                    }
                    else if (sourceExpr is InvocationExpressionSyntax innerInvocationExpr)
                    {
                        argumentLists.Push(innerInvocationExpr.ArgumentList);
                        sourceExpr = innerInvocationExpr.Expression;
                    }
                    else if (sourceExpr is ParenthesizedExpressionSyntax innerParenExpr)
                    {
                        sourceExpr = innerParenExpr.Expression;
                    }
                    else
                    {
                        // Clearly we don't know how to handle this expression,
                        // break so we don't get into an infinite loop
                        break;
                    }
                }

                if (sourceType is null)
                    return null;

                names.Reverse();

                foreach (var name in names)
                {
                    var memberName = name.ToString();

                    var prop = sourceType.FindPropertyDeep(memberName);
                    if (prop is not null)
                    {
                        sourceType = prop.PropertyType;
                        continue;
                    }

                    if (sourceType.SupportsCanonicalInstance)
                    {
                        var canonicalInstance = sourceType.FindCanonicalInstance(memberName);
                        if (canonicalInstance is not null)
                        {
                            sourceType = ctx.GetTypeSchemaFromRuntimeType(canonicalInstance.GetType());
                            continue;
                        }
                    }

                    var argumentList = argumentLists.Pop();

                    var objectType = UIXTypes.MapIDToType(UIXTypeID.Object);
                    var argumentTypes = argumentList.Arguments
                        .Select(a => GuessExpressionReturnType(a.Expression, ctx, parentSchema))
                        .Select(at => at ?? objectType)
                        .ToArray();
                    
                    var method = sourceType.FindMethodDeep(memberName, argumentTypes);
                    if (method is not null)
                    {
                        sourceType = method.ReturnType;
                        continue;
                    }

                    throw new InvalidOperationException($"Could not find property or method '{memberName}' on type '{sourceType.Name}'");
                }

                return sourceType;
            }
            catch { }
        }
        else if (expr is CastExpressionSyntax castExpr)
        {
            var castTargetName = QualifiedTypeName.Parse(castExpr.Type.ToString());
            return ctx.GetImportedType(castTargetName);
        }
        else if (expr is LiteralExpressionSyntax literalExpr)
        {
            return literalExpr.Kind() switch
            {
                // FIXME: This should be more specific. Detect the best numeric type.
                SyntaxKind.NumericLiteralExpression => UIXTypes.MapIDToType(UIXTypeID.Int32),
                SyntaxKind.Utf8StringLiteralExpression or 
                SyntaxKind.StringLiteralExpression => UIXTypes.MapIDToType(UIXTypeID.String),
                SyntaxKind.CharacterLiteralExpression => UIXTypes.MapIDToType(UIXTypeID.Char),
                SyntaxKind.TrueLiteralExpression or
                SyntaxKind.FalseLiteralExpression => UIXTypes.MapIDToType(UIXTypeID.Boolean),

                // `null` doesn't tell us what type it should be
                SyntaxKind.NullLiteralExpression => null,

                SyntaxKind.ArgListExpression or
                SyntaxKind.DefaultLiteralExpression or
                _ => throw new NotImplementedException(),
            };
        }
        else if (expr is ObjectCreationExpressionSyntax newExpr)
        {
            var typeName = QualifiedTypeName.Parse(newExpr.Type.ToString());
            return ctx.GetImportedType(typeName);
        }

        return null;
    }
}

internal static class IrisObjectExtensions
{
    public static object Unwrap(this object obj) => obj is IrisObject irisObject ? irisObject.Object : obj;
}
