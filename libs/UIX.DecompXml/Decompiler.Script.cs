using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Iris.Asm.Models;
using Microsoft.Iris.DecompXml.Extensions;
using Microsoft.Iris.DecompXml.Mock;
using Microsoft.Iris.Markup;
using Microsoft.Iris.Markup.UIX;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Microsoft.Iris.DecompXml;

partial class Decompiler
{
    private static readonly TypeSchema _listType = UIXTypes.MapIDToType(UIXTypeID.List);
    private static readonly TypeSchema _dictionaryType = UIXTypes.MapIDToType(UIXTypeID.Dictionary);

    private SyntaxTree DecompileScript(uint startOffset, MarkupTypeSchema export)
    {
        var statements = DecompileMethod(startOffset, export);
        return CreateTree(statements, startOffset);
    }

    public List<StatementSyntax> DecompileMethod(uint startOffset, MarkupTypeSchema export)
    {
        var methodBody = _context.GetMethodBody(startOffset).ToArray();

        var cfa = new ControlFlowAnalyzer(methodBody);
        var controlBlocks = cfa.ControlBlocks;
        var dotGraph = cfa.SerializeToGraphviz();
        _context.Log(TraceLevel.Verbose, dotGraph);

        HashSet<uint> foreachLoopHeadOffsets = [];
        
        Stack<uint> nullCoalesceEndOffsets = [];
        Stack<ExpressionSyntax> nullCoalesceExpressions = [];

        Dictionary<string, TypeSchema> scopedLocals = [];
        Stack<object> stack = new();

        for (int i = 0; i < methodBody.Length; i++)
        {
            var instruction = methodBody[i];

            var opCode = instruction.OpCode;
            var offset = instruction.Offset;
                
            if (nullCoalesceEndOffsets.TryPeek(out var nullCoalesceEndOffset)
                && offset == nullCoalesceEndOffset)
            {
                nullCoalesceEndOffsets.Pop();
                var initialNullExpression = nullCoalesceExpressions.Pop();
                var alternativeNullExpression = IrisExpression.ToSyntax(stack.Pop(), offset, _context);

                var nullCoalescingExpr = BinaryExpression(SyntaxKind.CoalesceExpression,
                    initialNullExpression, alternativeNullExpression);
                stack.Push(nullCoalescingExpr);
            }

            try
            {
                switch (opCode)
                {
                    case OpCode.MethodInvoke:
                        var methodSchema = _context.GetImportedMethod(instruction.Operands.First());

                        // `Enumerator GetEnumerator()` marks the start of a foreach loop
                        if (!methodSchema.Name.Equals("GetEnumerator", StringComparison.InvariantCulture)
                            || methodSchema.IsStatic
                            || methodSchema.ParameterTypes.Length != 0
                            || methodSchema.ReturnType != UIXTypes.MapIDToType(UIXTypeID.Enumerator))
                        {
                            goto default;
                        }

                        var preheaderBlock = cfa.GetByInstruction(instruction);

                        var headOffset = preheaderBlock.NextOffset;
                        foreachLoopHeadOffsets.Add(headOffset);

                        var headBlock = cfa.GetByStartOffset(headOffset);
                        var exitOffset = ((BasicControlFlowBlock)headBlock).BranchTargetOffset;
                        var loopBodyEndOffset = methodBody
                            .Select(i => i.Offset)
                            .OrderByDescending(i => i)
                            .SkipWhile(i => i >= exitOffset)
                            .First();

                        var forEachBlockInfo = new ForEachBlockInfo
                        {
                            Source = IrisExpression.ToSyntax(stack.Pop(), offset, _context),
                        };

                        var foreachBlock = new CodeBlock(offset, loopBodyEndOffset, forEachBlockInfo);
                        cfa.PushBlock(foreachBlock);

                        break;

                    case OpCode.MethodInvokePeek:
                        var methodSchemaPeek = _context.GetImportedMethod(instruction.Operands.First());

                        // `bool MoveNext()` marks the start of a foreach loop
                        if (methodSchemaPeek.Name.Equals("MoveNext", StringComparison.InvariantCulture)
                            && !methodSchemaPeek.IsStatic
                            && methodSchemaPeek.ParameterTypes.Length == 0
                            && methodSchemaPeek.ReturnType == UIXTypes.MapIDToType(UIXTypeID.Boolean))
                        {
                            // Ignore MoveNext calls when in a foreach loop, as long as we haven't already initialized this loop
                            if (!cfa.TryPeekBlockInfo<ForEachBlockInfo>(out var forEachBlockInfo1) || forEachBlockInfo1.Type is not null)
                                goto default;
                            
                            break;
                        }
                        
                        goto default;

                    case OpCode.PushConstant:
                        var constant = _context.GetConstant(instruction.Operands.First());
                        stack.Push(IrisExpression.ToSyntax(constant, offset, _context));
                        break;

                    case OpCode.PushNull:
                        stack.Push(LiteralExpression(SyntaxKind.NullLiteralExpression)
                            .WithOffset(offset));
                        break;

                    case OpCode.DiscardValue:
                        if (stack.Pop().Unwrap() is ExpressionSyntax expr)
                        {
                            if (expr is ParenthesizedExpressionSyntax parenExpr)
                                expr = parenExpr.Expression;

                            if (cfa.TryGetLastStatement(out var lastStatement))
                            {
                                if (lastStatement.DescendantNodes().Any(n => n.IsEquivalentTo(expr)))
                                    break;
                            }

                            if (!expr.IsStatementExpression())
                                break;

                            cfa.AppendToBlock(ExpressionStatement(expr));
                        }
                        break;

                    case OpCode.LookupSymbol:
                        var symbolIndex = (ushort)instruction.Operands.ElementAt(0).Value;
                        var foundSymbolReference = export.SymbolReferenceTable[symbolIndex];
                        stack.Push(IrisExpression.ToSyntax(foundSymbolReference, offset));
                        break;

                    case OpCode.WriteSymbol:
                    case OpCode.WriteSymbolPeek:
                        var writeSymbolIndex = (ushort)instruction.Operands.First().Value;

                        var newSymbolValue = opCode is OpCode.WriteSymbolPeek
                            ? stack.Peek() : stack.Pop();

                        var symbolRef = export.SymbolReferenceTable[writeSymbolIndex];
                        var symbolIdentifierExpr = IrisExpression.ToSyntax(symbolRef, null);
                        var newSymbolValueExpr = SimplifyExpression(IrisExpression.ToSyntax(newSymbolValue, offset, _context), true);

                        StatementSyntax symbolWriteExpr;

                        if (symbolRef.Origin is SymbolOrigin.ScopedLocal && !scopedLocals.ContainsKey(symbolRef.Symbol))
                        {
                            // Scoped locals need to be declared the first time they're assigned
                            TypeSchema typeSchema = null;
                            if (newSymbolValue.Unwrap() is SymbolReference { Origin: SymbolOrigin.ScopedLocal } newSymbolValueRef)
                            {
                                scopedLocals.TryGetValue(newSymbolValueRef.Symbol, out typeSchema);
                            }

                            var newSymbolIrisObj = IrisObject.Create(newSymbolValue, typeSchema, _context, export);
                            typeSchema = newSymbolIrisObj.Type ?? UIXTypes.MapIDToType(UIXTypeID.Object);

                            symbolWriteExpr = LocalDeclarationStatement(VariableDeclaration(
                                IrisExpression.ToSyntax(typeSchema, null, _context),
                                SingletonSeparatedList(
                                    VariableDeclarator(symbolRef.Symbol)
                                        .WithInitializer(EqualsValueClause(newSymbolValueExpr))
                                )
                            ));

                            scopedLocals[symbolRef.Symbol] = typeSchema;
                        }
                        else
                        {
                            var symbolAssignmentExpr = AssignmentExpression(SyntaxKind.SimpleAssignmentExpression,
                                symbolIdentifierExpr,
                                newSymbolValueExpr
                            );
                            symbolWriteExpr = ExpressionStatement(symbolAssignmentExpr);
                        }

                        cfa.AppendToBlock(symbolWriteExpr.WithOffset(offset));
                        break;

                    case OpCode.PropertyAssign:
                    case OpCode.PropertyAssignStatic:
                        var propToSet = _context.GetImportedProperty(instruction.Operands.First());

                        var propSetTarget = opCode is OpCode.PropertyAssignStatic
                            ? propToSet.Owner
                            : stack.Pop();

                        var propertySetExpression = AssignmentExpression(SyntaxKind.SimpleAssignmentExpression,
                            MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression,
                                IrisExpression.ToSyntax(propSetTarget, null, _context),
                                IdentifierName(propToSet.Name)
                            ),
                            IrisExpression.ToSyntax(stack.Peek(), null, _context)
                        );

                        cfa.AppendToBlock(ExpressionStatement(propertySetExpression).WithOffset(offset));
                        break;

                    case OpCode.PropertyGetPeek:
                        // PGETP is only used in foreach loops

                        if (!cfa.TryPeekBlockInfo<ForEachBlockInfo>(out var forEachBlockInfo2))
                            throw new InvalidOperationException("Unexpected call to Current outside of a foreach loop");

                        var propToGet = _context.GetImportedProperty(instruction.Operands.First());

                        // `object Current` gets the item for this iteration of the loop
                        if (!propToGet.Name.Equals("Current", StringComparison.InvariantCulture)
                            || propToGet.IsStatic
                            || !propToGet.CanRead
                            || propToGet.PropertyType != UIXTypes.MapIDToType(UIXTypeID.Object))
                        {
                            throw new InvalidOperationException("Unexpected PGETP instruction in foreach loop");
                        }

                        var vtcInstruction = methodBody[++i];
                        if (vtcInstruction.OpCode is not OpCode.VerifyTypeCast)
                            throw new InvalidOperationException($"Expected a VTC instruction, got {vtcInstruction.OpCode}");

                        var loopVariableType = _context.GetImportedType(vtcInstruction.Operands.First());

                        var wsymInstruction = methodBody[++i];
                        if (wsymInstruction.OpCode is not OpCode.WriteSymbol)
                            throw new InvalidOperationException($"Expected a WSYM instruction, got {wsymInstruction.OpCode}");
                        
                        var loopVariableSymbol = export.SymbolReferenceTable[(ushort)wsymInstruction.Operands.First().Value].Symbol;

                        forEachBlockInfo2.Type = IrisExpression.ToSyntax(loopVariableType, null, _context);
                        forEachBlockInfo2.Identifier = loopVariableSymbol;

                        scopedLocals[loopVariableSymbol] = loopVariableType;

                        stack.Push(IdentifierName(loopVariableSymbol).WithOffset(offset));

                        break;

                    case OpCode.VerifyTypeCast:
                        var objToCast = stack.Pop();
                        var typeToCastTo = _context.GetImportedType(instruction.Operands.First());

                        var castExpr = CastExpression(
                            IrisExpression.ToSyntax(typeToCastTo, null, _context),
                            IrisExpression.ToSyntax(objToCast, null, _context)
                        );

                        stack.Push(Parenthesize(castExpr).WithOffset(offset));
                        break;
                    
                    case OpCode.JumpIfNullPeek:
                        // Used only in null-coalescing expressions
                        var initialCoalesceExpression = IrisExpression.ToSyntax(stack.Peek(), offset, _context);
                        var nullCoalesceOffset = (uint)instruction.Operands.First().Value;
                        
                        nullCoalesceExpressions.Push(initialCoalesceExpression);
                        break;

                    case OpCode.JumpIfFalse:
                    case OpCode.JumpIfFalsePeek:
                    case OpCode.JumpIfTruePeek:
                        var jumpToOffset = (uint)instruction.Operands.First().Value;

                        if (opCode is OpCode.JumpIfFalse && cfa.TryPeekBlockInfo<ForEachBlockInfo>(out var jmpfForEachBlockInfo)
                            && jmpfForEachBlockInfo.Type is null)
                            break;

                        var isPeek = opCode is OpCode.JumpIfFalsePeek or OpCode.JumpIfTruePeek;
                        var jumpCondition = IrisExpression.ToSyntax(isPeek ? stack.Peek() : stack.Pop(), offset, _context);

                        if (opCode is OpCode.JumpIfFalse)
                        {
                            // JMPF is used to evaluate the branch condition
                            var ifBlockEndOffset = methodBody.AsEnumerable()
                               .Reverse()
                               .SkipWhile(i2 => i2.Offset >= jumpToOffset)
                               .First()
                               .Offset;

                            var ifBlock = new CodeBlock(offset, ifBlockEndOffset, new IfBlockInfo(jumpCondition));
                            cfa.PushBlock(ifBlock);
                        }
                        else
                        {
                            // JMPFP and JMPTP are only used to implement short-circuiting
                            var ifCondition = SimplifyExpression(jumpCondition);
                            stack.Push(ifCondition);
                        }

                        break;

                    case OpCode.Jump:
                        var jumpOffset = (uint)instruction.Operands.First().Value;

                        if (methodBody[i - 1].OpCode is OpCode.JumpIfNullPeek)
                        {
                            // Part of a null-coalescing expression, not a for loop
                            nullCoalesceEndOffsets.Push(jumpOffset);
                            break;
                        }

                        CodeBlock currentForEachBlock = null;
                        ForEachBlockInfo jmpForEachBlockInfo = null;

                        foreach (var block in cfa.BlockStack)
                        {
                            currentForEachBlock = block;
                            jmpForEachBlockInfo = block.Info as ForEachBlockInfo;

                            if (jmpForEachBlockInfo is not null)
                                break;
                        }

                        if (jumpOffset < offset)
                        {
                            if (!foreachLoopHeadOffsets.Contains(jumpOffset))
                                throw new NotImplementedException("For and while loops are not supported at this time.");

                            if (currentForEachBlock is null)
                                throw new NotImplementedException($"Unexpected backwards JMP at 0x{offset:X}");

                            // Continue statements look like premature jumps back to the loop header
                            if (currentForEachBlock.EndOffset > offset)
                                cfa.AppendToBlock(ContinueStatement().WithOffset(offset));
                        }
                        else
                        {
                            // Break statements look like premature jumps to the loop tail
                            if (currentForEachBlock is not null && currentForEachBlock.EndOffset < jumpOffset)
                            {
                                cfa.AppendToBlock(BreakStatement().WithOffset(offset));
                                break;
                            }
                            
                            // Not a loop, but part of an if block
                            var jumpTargetInstruction = methodBody.AsEnumerable()
                                .First(i2 => i2.Offset == jumpOffset);
                            var currentControlBlock = controlBlocks
                                .First(b => b.Body.Last().Offset == offset);
                            
                            if (jumpTargetInstruction.OpCode is OpCode.ReturnValue or OpCode.ReturnVoid
                                && currentControlBlock.Body[..^1].All(i2 => i2.OpCode is OpCode.ClearSymbol))
                            {
                                // Part of a non-trailing return statement
                                cfa.BlockStack.Peek().Statements.Add(ReturnStatement());
                            }
                            else
                            {
                                // End of an if block, where it skips over else block

                                // Figure out where the else block ends by searching for the last instruction
                                // jumped over
                                var elseBlockEndOffset = methodBody.AsEnumerable()
                                    .Reverse()
                                    .SkipWhile(i2 => i2.Offset >= jumpOffset)
                                    .First()
                                    .Offset;

                                var elseBlock = new CodeBlock(offset, elseBlockEndOffset, new ElseBlockInfo());
                                cfa.PushBlock(elseBlock);
                            }
                        }

                        break;

                    case OpCode.ReturnValue:
                        var returnStatement = ReturnStatement(IrisExpression.ToSyntax(stack.Pop(), offset, _context));
                        cfa.AppendToBlock(returnStatement.WithOffset(offset));
                        break;

                    case OpCode.ReturnVoid:
                        // Include return statement when we're not in the main block (which would return anyway)
                        // or when we're not at the end of the function
                        if (cfa.BlockStack.Count > 1 || i + 1 < methodBody.Length)
                            cfa.AppendToBlock(ReturnStatement().WithOffset(offset));
                        break;

                    case OpCode.ClearSymbol:
                        // Ignore these instructions
                        break;

                    default:
                        if (!TryDecompileExpression(instruction, stack, cfa, export))
                        {
                            var unsupportedComment = Comment($"// Unsupported instruction: {instruction}");
                            cfa.AppendToBlock(EmptyStatement()
                                .WithLeadingTrivia(unsupportedComment)
                                .WithOffset(offset));
                        }
                        break;
                }

                cfa.FinalizeCompletedBlocks(offset);
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to decompile instruction `{instruction}` @ 0x{instruction.Offset:X} in script for {export.Name}", ex);
            }
        }

        if (cfa.BlockStack.Count > 1)
            throw new InvalidOperationException($"Failed to decompile script for {export.Name}, more than one top-level code block");
        if (cfa.BlockStack.Count < 0)
            throw new InvalidOperationException($"Failed to decompile script for {export.Name}, no top-level code blocks");

        // Unwrap top-most block to avoid extra curly braces around entire script
        return cfa.BlockStack.Pop().Statements;
    }

    private MethodDeclarationSyntax DecompileMethodDeclaration(MarkupMethodSchema exportedMethod, MarkupTypeSchema exportedType)
    {
        var method = exportedMethod;
        
        // Virtual method schemas don't immediately contain the code and do not have a valid script ID
        if (method.IsVirtual)
        {
            method = method.FindVirtualMethod(exportedType);
            if (method.Owner != exportedType)
                return null;
        }
        
        var implementingType = MarkupTypeSchema.ResolveScriptId(exportedType, method.CodeOffset, out var offset);
        var methodBody = DecompileMethod(offset, exportedType);

        var parameters = method.ParameterTypes
            .Zip(method.ParameterNames, (t, n) => Parameter(Identifier(n)).WithType(IrisExpression.ToSyntax(t, null, _context)));

        var modifiers = new SyntaxTokenList();
        
        // See ValidateMethod for handling of virtual and override keywords
        if (exportedMethod.IsVirtual)
            modifiers.Add(Token(SyntaxKind.VirtualKeyword));
        else if (implementingType.VirtualMethods.Contains(method))
            modifiers.Add(Token(SyntaxKind.OverrideKeyword));

        return MethodDeclaration(
                IrisExpression.ToSyntax(method.ReturnType, null, _context),
                method.Name
            )
            .WithParameterList(ParameterList([..parameters]))
            .WithBody(Block(methodBody))
            .WithModifiers(modifiers);
    }

    private void AddMethodAttribute(List<StatementSyntax> statements, string attributeName)
    {
        var attribute = Attribute(IdentifierName(attributeName));
        statements[0] = statements[0]
            .AddAttributeLists(AttributeList([attribute]));
    }

    private void AnalyzeRefreshMethod(uint startOffset, MarkupTypeSchema initType, string methodName = "")
    {
        var methodBody = _context.GetMethodBody(startOffset).ToArray();

        Stack<object> stack = new();
        stack.Push(initType);

        for (int i = 0; i < methodBody.Length; i++)
        {
            var instruction = methodBody[i];
            var offset = instruction.Offset;

            try
            {
                switch (instruction.OpCode)
                {
                    case OpCode.LookupSymbol:
                        var symbolIndex = (ushort)instruction.Operands.ElementAt(0).Value;
                        stack.Push(initType.SymbolReferenceTable[symbolIndex]);
                        break;

                    case OpCode.PropertyGet:
                    case OpCode.PropertyGetStatic:
                        var propToGet = _context.GetImportedProperty(instruction.Operands.First());

                        var propGetTarget = instruction.OpCode switch
                        {
                            OpCode.PropertyGet => stack.Pop(),
                            OpCode.PropertyGetPeek => stack.Peek(),
                            _ => propToGet.Owner,
                        };

                        var propertyGetExpression = MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression,
                            IrisExpression.ToSyntax(propGetTarget, offset, _context),
                            IdentifierName(propToGet.Name)
                        );

                        stack.Push(propertyGetExpression);
                        break;

                    case OpCode.Listen:
                    case OpCode.DestructiveListen:
                        var listenerIndex = (ushort)instruction.Operands.ElementAt(0).Value;
                        var listenerType = (ListenerType)(byte)instruction.Operands.ElementAt(1).Value;
                        var watchIndex = (ushort)instruction.Operands.ElementAt(2).Value;
                        var scriptId = (uint)instruction.Operands.ElementAt(3).Value;

                        var refreshOffset = uint.MaxValue;
                        if (instruction.OpCode is OpCode.DestructiveListen)
                            refreshOffset = (uint)instruction.Operands.ElementAt(4).Value;

                        string watch = null;
                        switch (listenerType)
                        {
                            case ListenerType.Property:
                                watch = _context.ImportTables.PropertyImports[watchIndex].Name;
                                break;

                            case ListenerType.Event:
                                watch = _context.ImportTables.EventImports[watchIndex].Name;
                                break;

                            case ListenerType.Symbol:
                                watch = initType.SymbolReferenceTable[watchIndex].Symbol;
                                break;
                        }

                        // What does this mean?
                        if (scriptId is uint.MaxValue)
                            break;

                        object handlerObj = stack.Peek();

                        var markupTypeSchema = initType.ResolveScriptId(scriptId, out var scriptOffset);

                        if (!_context.TryGetScriptContent(initType, scriptOffset, out var scriptContent))
                        {
                            var statements = DecompileMethod(scriptOffset, initType);

                            // TODO: remove me
                            if (statements is null)
                                break;

                            scriptContent = CreateTree(statements, scriptOffset);
                            _context.SetScriptContent(initType, scriptOffset, scriptContent);
                        }

                        var scriptRoot = scriptContent.GetRoot();

                        if (listenerType is not ListenerType.Symbol)
                        {
                            var memberAccessExpr = MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression,
                                IrisExpression.ToSyntax(handlerObj, offset, _context),
                                IdentifierName(watch));

                            var attributeArgument = AttributeArgument(memberAccessExpr);
                            var attributeName = IdentifierName("DeclareTrigger");
                            
                            var firstStatement = scriptRoot.DescendantNodes().OfType<StatementSyntax>().First();

                            // Avoid adding duplicate triggers
                            var existingTriggers = firstStatement.AttributeLists
                                .SelectMany(al => al.Attributes)
                                .Where(a => a.Name.IsEquivalentTo(attributeName))
                                .SelectMany(a => a.ArgumentList.Arguments)
                                .ToList();

                            var hasDuplicateTrigger = existingTriggers
                                .Any(arg => arg.IsEquivalentTo(attributeArgument)
                                    || (arg.Expression is MemberAccessExpressionSyntax argExpr && argExpr.Expression.IsEquivalentTo(memberAccessExpr)));

                            if (!hasDuplicateTrigger)
                            {
                                // Remove redundant triggers. For example, if we're adding `Management.ScreenGraphicsSlider.ChosenValue`
                                // we don't need to trigger on `Management.ScreenGraphicsSlider`.
                                var precursorTriggers = existingTriggers
                                    .Select(argExpr =>  argExpr.Expression)
                                    .OfType<MemberAccessExpressionSyntax>()
                                    .Where(memberAccessExpr.Expression.IsEquivalentTo)
                                    .Select(e => (AttributeArgumentSyntax)e.Parent)
                                    .ToList();

                                foreach (var precursorTrigger in precursorTriggers)
                                    existingTriggers.Remove(precursorTrigger);
                                existingTriggers.Add(attributeArgument);

                                // Reconstruct existing and new attributes
                                var attributes = existingTriggers
                                    .Select(arg => Attribute(attributeName, AttributeArgumentList(SingletonSeparatedList(arg))));

                                var newFirstStatement = firstStatement
                                    .WithAttributeLists(SingletonList(AttributeList(SeparatedList(attributes))));
                                scriptRoot = RecursiveReplaceNode(firstStatement, newFirstStatement);
                            }
                        }

#if false
                        SyntaxNode node = scriptRoot
                            .DescendantNodes()
                            .OfType<MemberAccessExpressionSyntax>()
                            .Where(expr => expr.Parent is not AttributeArgumentSyntax)
                            .FirstOrDefault(n => n.Expression.ToString() == $"{handlerObj}" && n.Name.ToString() == watch);

                        if (node is not null)
                        {
                            var octothorpeTrivia = SkippedTokensTrivia()
                                .AddTokens(BadToken(TriviaList(), "#", TriviaList()));

                            SyntaxNode newNode = node
                                .WithLeadingTrivia(TriviaList(Trivia(octothorpeTrivia)))
                                .WithTrailingTrivia(TriviaList(Trivia(octothorpeTrivia)));

                            scriptRoot = RecursiveReplaceNode(node, newNode);
                        }
#endif

                        _context.SetScriptContent(initType, scriptOffset, scriptRoot.SyntaxTree);
                        break;
                }
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to analyze instruction `{instruction}` @ 0x{instruction.Offset:X}, {methodName}[{i}]", ex);
            }
        }
    }

    private static SyntaxNode RecursiveReplaceNode(SyntaxNode oldNode, SyntaxNode newNode)
    {
        var parent = oldNode.Parent;
        while (parent is not null)
        {
            newNode = oldNode.Parent.ReplaceNode(oldNode, newNode);
            oldNode = oldNode.Parent;
            parent = oldNode.Parent;
        }
        return newNode;
    }

    public static SyntaxTree CreateTree(IEnumerable<StatementSyntax> statements, uint? startOffset = null)
    {
        var root = CompilationUnit()
            .WithMembers(
                [.. statements.Select(GlobalStatement)]
            );

        if (startOffset is not null)
            root = root.WithOffset(startOffset.Value);

        return SyntaxTree(root);
    }

    public static string FormatSyntaxNode(SyntaxNode root, CancellationToken cancellationToken = default)
    {
        return root
            .NormalizeWhitespace()
            .SyntaxTree
            .GetText(cancellationToken)
            .ToString();
    }

    private bool TryDecompileExpression(Instruction instruction, Stack<object> stack, ControlFlowAnalyzer cfa = null,
        MarkupTypeSchema parentSchema = null)
    {
        var opCode = instruction.OpCode;
        var offset = instruction.Offset;

        switch (opCode)
        {
            case OpCode.PushThis:
                stack.Push(IrisObject.Create(ThisExpression(), parentSchema, _context));
                break;

            case OpCode.ConstructObject:
            case OpCode.ConstructObjectParam:
                var typeToCtor = _context.GetImportedType(instruction.Operands.First());

                List<ArgumentSyntax> ctorParameters = [];
                if (opCode is OpCode.ConstructObjectParam)
                {
                    var ctorSchema = _context.GetImportedConstructor(instruction.Operands.ElementAt(1));

                    int ctorParameterCount = ctorSchema.ParameterTypes.Length;
                    ctorParameters.Capacity = ctorParameterCount;

                    for (ctorParameterCount--; ctorParameterCount >= 0; ctorParameterCount--)
                    {
                        var parameter = IrisExpression.ToSyntax(stack.Pop(), null, _context);
                        ctorParameters.Add(Argument(parameter));
                    }
                    ctorParameters.Reverse();
                }

                var objectCreationExpression = ObjectCreationExpression(
                    IrisExpression.ToSyntax(typeToCtor, null, _context),
                    ArgumentList([..ctorParameters]),
                    null
                ).WithOffset(offset);
                
                stack.Push(IrisObject.Create(objectCreationExpression, typeToCtor, _context, parentSchema));
                break;

            case OpCode.MethodInvoke:
            case OpCode.MethodInvokePeek:
            case OpCode.MethodInvokeStatic:
            case OpCode.MethodInvokePushLastParam:
            case OpCode.MethodInvokeStaticPushLastParam:
                var methodSchema = _context.GetImportedMethod(instruction.Operands.First());

                int parameterCount = methodSchema.ParameterTypes.Length;
                var parameters = new ArgumentSyntax[parameterCount];
                for (parameterCount--; parameterCount >= 0; parameterCount--)
                {
                    var parameter = IrisExpression.ToSyntax(stack.Pop(), offset, _context);
                    parameters[parameterCount] = Argument(parameter);
                }

                var targetObj = opCode switch
                {
                    OpCode.MethodInvokeStatic or
                    OpCode.MethodInvokeStaticPushLastParam => methodSchema.Owner,
                    OpCode.MethodInvokePeek => stack.Peek(),
                    _ => stack.Pop(),
                };

                var methodTargetExpression = IrisExpression.ToSyntax(targetObj, null, _context);

                ExpressionSyntax methodResult;
                if ((methodSchema.Owner == _listType || methodSchema.Owner == _dictionaryType)
                    && methodSchema.Name.Equals("get_Item", StringComparison.InvariantCulture))
                {
                    // Use brackets for list and dictionary indexing
                    methodResult = ElementAccessExpression(methodTargetExpression, BracketedArgumentList([.. parameters]));
                }
                else if (methodSchema.Owner == _dictionaryType
                    && methodSchema.Name.Equals("set_Item", StringComparison.InvariantCulture)
                    && parameters.Length is 2)
                {
                    // Use brackets for dictionary assignments
                    methodResult = AssignmentExpression(
                        SyntaxKind.SimpleAssignmentExpression,
                        ElementAccessExpression(methodTargetExpression, BracketedArgumentList([parameters[0]])),
                        parameters[1].Expression);
                }
                else
                {
                    var methodExpression = MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression,
                        methodTargetExpression,
                        IdentifierName(methodSchema.Name)
                    );
                    methodResult = InvocationExpression(methodExpression, ArgumentList([.. parameters]));
                }

                if (methodSchema.ReturnType != VoidSchema.Type)
                {
                    stack.Push(IrisObject.Create(methodResult.WithOffset(offset), methodSchema.ReturnType,
                        _context, parentSchema));
                }
                else
                {
                    cfa?.AppendToBlock(ExpressionStatement(methodResult).WithOffset(offset));
                }

                if (opCode is OpCode.MethodInvokePushLastParam or OpCode.MethodInvokeStaticPushLastParam)
                {
                    stack.Push(IrisObject.Create(parameters[^1].Expression, methodSchema.ParameterTypes[^1],
                        _context, parentSchema));
                }
                break;

            case OpCode.PropertyGet:
            case OpCode.PropertyGetPeek:
            case OpCode.PropertyGetStatic:
                var propToGet = _context.GetImportedProperty(instruction.Operands.First());

                var propGetTarget = instruction.OpCode switch
                {
                    OpCode.PropertyGet => stack.Pop(),
                    OpCode.PropertyGetPeek => stack.Peek(),
                    _ => propToGet.Owner,
                };

                var propertyGetExpression = MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression,
                    IrisExpression.ToSyntax(propGetTarget, null, _context),
                    IdentifierName(propToGet.Name)
                ).WithOffset(offset);

                stack.Push(IrisObject.Create(propertyGetExpression, propToGet.PropertyType, _context, parentSchema));
                break;

            case OpCode.Operation:
                DecompileOperation(instruction, stack);
                break;

            case OpCode.IsCheck:
                var typeToCheckFor = _context.GetImportedType(instruction.Operands.First());
                var objToCheck = stack.Pop();

                var isPatternExpression = IsPatternExpression(
                    IrisExpression.ToSyntax(objToCheck, null, _context),
                    TypePattern(IrisExpression.ToSyntax(typeToCheckFor, null, _context))
                ).WithOffset(offset);

                stack.Push(IrisObject.Create(isPatternExpression, typeToCheckFor, _context, parentSchema));
                break;
            
            case OpCode.As:
                typeToCheckFor = _context.GetImportedType(instruction.Operands.First());
                objToCheck = stack.Pop();

                var asExpression = BinaryExpression(
                    SyntaxKind.AsExpression,
                    IrisExpression.ToSyntax(objToCheck, null, _context),
                    IrisExpression.ToSyntax(typeToCheckFor, null, _context)
                ).WithOffset(offset);
                
                stack.Push(IrisObject.Create(asExpression, typeToCheckFor, _context, parentSchema));
                break;

            case OpCode.TypeOf:
                var typeOfSchema = _context.GetImportedType(instruction.Operands.First());
                var typeOfExpr = TypeOfExpression(IrisExpression.ToSyntax(typeOfSchema, offset, _context));
                stack.Push(IrisObject.Create(typeOfExpr, typeOfSchema, _context, parentSchema));
                break;

            case OpCode.ConvertType:
                var destinationTypeSchema = _context.GetImportedType(instruction.Operands.First());
                var typeCastExpr = Parenthesize(CastExpression(
                    IrisExpression.ToSyntax(destinationTypeSchema, null, _context),
                    Parenthesize(IrisExpression.ToSyntax(stack.Pop(), offset, _context))
                ));
                stack.Push(IrisObject.Create(typeCastExpr, destinationTypeSchema, _context, parentSchema));
                break;

            case OpCode.InitializeInstance: // Always handled by ConstructObject
                return true;

            default:
                return false;
        }

        return true;
    }

    private ExpressionSyntax DecompileOperation(Instruction instruction, Stack<object> stack)
    {
        var offset = instruction.Offset;
        var op = instruction.OperationType.Value;
        var isUnary = TypeSchema.IsUnaryOperation(op);
        var opSyntax = OperationToSyntaxKind(op);

        ExpressionSyntax operationExpr;

        if (isUnary)
        {
            var left = Parenthesize(IrisExpression.ToSyntax(stack.Pop(), offset, _context));
            var isPostfix = op is OperationType.PostIncrement or OperationType.PostDecrement;

            operationExpr = isPostfix
                ? PostfixUnaryExpression(opSyntax, left)
                : PrefixUnaryExpression(opSyntax, left);
        }
        else
        {
            var right = IrisExpression.ToSyntax(stack.Pop(), null, _context);
            var left = IrisExpression.ToSyntax(stack.Pop(), null, _context);

            operationExpr = BinaryExpression(opSyntax,
                ParenthesizedExpression(left),
                ParenthesizedExpression(right)
            );
        }

        operationExpr = SimplifyExpression(operationExpr).WithOffset(offset);
        stack.Push(operationExpr);
        return operationExpr;
    }

    private static ExpressionSyntax LogicalNotOf(ExpressionSyntax originalExpression)
    {
        ExpressionSyntax negatedExpression = null;
        var innerExpression = originalExpression;

        if (originalExpression is ParenthesizedExpressionSyntax parenthesizedExpression)
            innerExpression = parenthesizedExpression.Expression;

        if (innerExpression is IsPatternExpressionSyntax isPatternExpression)
        {
            var baseTypePattern = isPatternExpression.Pattern;
            negatedExpression = isPatternExpression.WithPattern(UnaryPattern(baseTypePattern));
        }

        if (innerExpression is BinaryExpressionSyntax binaryExpression)
        {
            var notOperatorToken = SyntaxKind.None;
            var operatorToken = binaryExpression.OperatorToken.Kind();

            switch (operatorToken)
            {
                case SyntaxKind.EqualsEqualsToken:
                    notOperatorToken = SyntaxKind.ExclamationEqualsToken;
                    break;

                case SyntaxKind.ExclamationEqualsToken:
                    notOperatorToken = SyntaxKind.EqualsEqualsToken;
                    break;

                case SyntaxKind.LessThanToken:
                    notOperatorToken = SyntaxKind.GreaterThanEqualsToken;
                    break;

                case SyntaxKind.GreaterThanToken:
                    notOperatorToken = SyntaxKind.LessThanEqualsToken;
                    break;

                case SyntaxKind.LessThanEqualsToken:
                    notOperatorToken = SyntaxKind.GreaterThanToken;
                    break;

                case SyntaxKind.GreaterThanEqualsToken:
                    notOperatorToken = SyntaxKind.LessThanToken;
                    break;

                case SyntaxKind.AmpersandAmpersandToken:
                case SyntaxKind.BarBarToken:
                    // Apply De Morgan's laws
                    var invertedOperatorToken = operatorToken is SyntaxKind.AmpersandAmpersandToken
                        ? SyntaxKind.LogicalOrExpression : SyntaxKind.LogicalAndExpression;
                    negatedExpression = BinaryExpression(invertedOperatorToken,
                        LogicalNotOf(binaryExpression.Left),
                        LogicalNotOf(binaryExpression.Right));
                    break;
            }

            if (negatedExpression is null)
            {
                if (notOperatorToken is SyntaxKind.None)
                    throw new Exception($"Cannot take logical not of expression:\r\n{originalExpression}");
                negatedExpression = binaryExpression.WithOperatorToken(Token(notOperatorToken));
            }
        }

        negatedExpression ??= PrefixUnaryExpression(SyntaxKind.LogicalNotExpression, Parenthesize(originalExpression));

        if (originalExpression is ParenthesizedExpressionSyntax)
            negatedExpression = Parenthesize(negatedExpression);

        return negatedExpression;
    }

    private static ExpressionSyntax Parenthesize(ExpressionSyntax expression)
    {
        //if (expression is LiteralExpressionSyntax or IdentifierNameSyntax)
        //    return expression;

        return ParenthesizedExpression(expression);
    }

    private static ExpressionSyntax SimplifyExpression(ExpressionSyntax expression, bool canRemoveParentheses = false)
    {
        if (expression is PrefixUnaryExpressionSyntax prefixedExpression)
        {
            expression = prefixedExpression.WithOperand(SimplifyExpression(prefixedExpression.Operand, true));
        }
        else if (expression is PostfixUnaryExpressionSyntax postfixedExpression)
        {
            expression = postfixedExpression.WithOperand(SimplifyExpression(postfixedExpression.Operand, true));
        }
        else if (expression is AssignmentExpressionSyntax assignmentExpression)
        {
            expression = assignmentExpression.WithRight(SimplifyExpression(assignmentExpression.Right, true));
        }
        else if (expression is BinaryExpressionSyntax binaryExpression)
        {
            var left = SimplifyExpression(binaryExpression.Left, true);
            var right = SimplifyExpression(binaryExpression.Right, true);

            var leftBinaryExpr = left as BinaryExpressionSyntax;
            var rightBinaryExpr = right as BinaryExpressionSyntax;
            if (leftBinaryExpr is not null && rightBinaryExpr is not null)
            {
                if (!leftBinaryExpr.IsKind(rightBinaryExpr.Kind()))
                {
                    left = Parenthesize(left);
                    right = Parenthesize(right);
                }
            }

            expression = binaryExpression
                .WithLeft(left)
                .WithRight(right);
        }
        else if (expression is ParenthesizedExpressionSyntax parenthesizedExpression)
        {
            var innerExpression = parenthesizedExpression.Expression;
            canRemoveParentheses |= ExpressionNeverRequiresParenthesis(innerExpression);
        }

        if (canRemoveParentheses && expression is ParenthesizedExpressionSyntax pExpr)
            return pExpr.Expression;
        return expression;
    }

    private static bool ExpressionNeverRequiresParenthesis(ExpressionSyntax expr)
    {
        return expr is LiteralExpressionSyntax or IdentifierNameSyntax or ParenthesizedExpressionSyntax or InvocationExpressionSyntax
            or IsPatternExpressionSyntax;
    }

    private static SyntaxKind OperationToSyntaxKind(OperationType operation)
    {
        return operation switch
        {
            OperationType.MathAdd                       => SyntaxKind.AddExpression,
            OperationType.MathSubtract                  => SyntaxKind.SubtractExpression,
            OperationType.MathMultiply                  => SyntaxKind.MultiplyExpression,
            OperationType.MathDivide                    => SyntaxKind.DivideExpression,
            OperationType.MathModulus                   => SyntaxKind.ModuloExpression,
            OperationType.MathNegate                    => SyntaxKind.UnaryMinusExpression,

            OperationType.LogicalAnd                    => SyntaxKind.LogicalAndExpression,
            OperationType.LogicalOr                     => SyntaxKind.LogicalOrExpression,
            OperationType.LogicalNot                    => SyntaxKind.LogicalNotExpression,

            OperationType.RelationalEquals              => SyntaxKind.EqualsExpression,
            OperationType.RelationalNotEquals           => SyntaxKind.NotEqualsExpression,
            OperationType.RelationalLessThan            => SyntaxKind.LessThanExpression,
            OperationType.RelationalGreaterThan         => SyntaxKind.GreaterThanExpression,
            OperationType.RelationalLessThanEquals      => SyntaxKind.LessThanOrEqualExpression,
            OperationType.RelationalGreaterThanEquals   => SyntaxKind.GreaterThanOrEqualExpression,
            OperationType.RelationalIs                  => SyntaxKind.IsExpression,

            OperationType.PostIncrement                 => SyntaxKind.PostIncrementExpression,
            OperationType.PostDecrement                 => SyntaxKind.PostDecrementExpression,

            _ => throw new ArgumentException($"Invalid operation type '{operation}'", nameof(operation))
        };
    }
}
