using OmniSharp.Extensions.DebugAdapter.Protocol.Requests;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Iris.Data;
using Microsoft.Iris.Debug.SourceMap;
using Microsoft.Iris.DebugAdapter.Server.State;
using DapStackFrame = OmniSharp.Extensions.DebugAdapter.Protocol.Models.StackFrame;

namespace Microsoft.Iris.DebugAdapter.Server.Handlers;

internal class StackTraceHandler(ApplicationState appState, DebugSymbolResolver symbolResolver) : StackTraceHandlerBase
{
    public override async Task<StackTraceResponse> Handle(StackTraceArguments request, CancellationToken cancellationToken)
    {
        List<DapStackFrame> stackFrames = new(appState.StackFrames.Count);
        
        foreach (var irisStackFrame in appState.StackFrames)
        {
            var loadResultUri = irisStackFrame.InterpreterContext.LoadResult.Uri;

            int startLine = 0, startColumn = 0;
            int? endLine = null, endColumn = null;

            var sourceMap = await symbolResolver.GetForFileAsync(loadResultUri, cancellationToken);
            if (sourceMap is not null)
            {
                var mappingRecord = sourceMap.Mappings.GetNearestMappingToSource(new(0, irisStackFrame.CurrentOffset));

                if (mappingRecord?.OriginalPosition is not null)
                {
                    startLine = (int)mappingRecord.OriginalPosition.Line + 1;
                    startColumn = (int)mappingRecord.OriginalPosition.Column + 1;
                }

                if (mappingRecord?.OriginalPosition is OriginalSpanRecord originalSpan)
                {
                    endLine = (int)originalSpan.EndLine + 1;
                    endColumn = (int)originalSpan.EndColumn + 1;
                }
            }

            DapStackFrame stackFrame = new()
            {
                Id = irisStackFrame.Id,
                InstructionPointerReference = irisStackFrame.InstructionReference,
                Source = new()
                {
                    Name = Resource.GetResourceFileName(loadResultUri),
                    Path = Resource.GetResourceFileName(loadResultUri),
                },
                Line = startLine,
                Column = startColumn,
                EndLine = endLine,
                EndColumn = endColumn
            };
            
            stackFrames.Add(stackFrame);
        }

        return new StackTraceResponse
        {
            StackFrames = stackFrames
        };
    }
}
