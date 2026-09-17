using OmniSharp.Extensions.DebugAdapter.Protocol.Requests;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Iris.Debug.SourceMap;
using OmniSharp.Extensions.DebugAdapter.Protocol.Models;
using DapBreakpoint = OmniSharp.Extensions.DebugAdapter.Protocol.Models.Breakpoint;
using IrisBreakpoint = Microsoft.Iris.Debug.Data.Breakpoint;

namespace Microsoft.Iris.DebugAdapter.Server.Handlers;

internal class BreakpointHandler(DebugSymbolResolver symbolResolver)
    : ISetInstructionBreakpointsHandler, ISetBreakpointsHandler, ISetExceptionBreakpointsHandler,
    ISetDataBreakpointsHandler, ISetFunctionBreakpointsHandler, IBreakpointLocationsHandler
{
    public Task<SetInstructionBreakpointsResponse> Handle(SetInstructionBreakpointsArguments request, CancellationToken cancellationToken)
    {
        List<DapBreakpoint> dapBreakpoints = [];

        foreach (var requestedBreakpoint in request.Breakpoints)
        {
            var parts = requestedBreakpoint.InstructionReference.Split(['@'], 2);
            var loadUri = parts[0];
            var offset = Convert.ToUInt32(parts[1], 16);

            IrisBreakpoint irisBreakpoint = new(loadUri, offset);
            Application.DebugSettings.AddBreakpoint(irisBreakpoint);

            DapBreakpoint dapBreakpoint = new()
            {
                Id = irisBreakpoint.GetHashCode(),
                InstructionReference = requestedBreakpoint.InstructionReference,
                Verified = true,
            };
            dapBreakpoints.Add(dapBreakpoint);
        }

        SetInstructionBreakpointsResponse response = new()
        {
            Breakpoints = dapBreakpoints
        };
        return Task.FromResult(response);
    }

    public async Task<SetBreakpointsResponse> Handle(SetBreakpointsArguments request, CancellationToken cancellationToken)
    {
        // Debug symbols are required for setting source (line:column) breakpoints
        var sourceMap = await symbolResolver.GetForFileAsync(request.Source, cancellationToken);
        if (sourceMap is null)
            return new SetBreakpointsResponse();

        List<DapBreakpoint> dapBreakpoints = [];

        foreach (var requestedBreakpoint in request.Breakpoints ?? [])
        {
            // If no column is specified, get the first location that contains this line
            PositionRecord requestedSourcePosition = new(
                (uint)requestedBreakpoint.Line - 1,
                requestedBreakpoint.Column is not null
                    ? (uint)requestedBreakpoint.Column.Value - 1
                    : 0);

            var mappingRecord = sourceMap.Mappings.GetNearestMappingToGenerated(requestedSourcePosition);
            var generatedPosition = mappingRecord.GeneratedPosition;

            IrisBreakpoint irisBreakpoint = new(sourceMap.File, generatedPosition.Column);
            Application.DebugSettings.AddBreakpoint(irisBreakpoint);

            DapBreakpoint dapBreakpoint;

            if (mappingRecord.OriginalPosition is OriginalSpanRecord sourceSpan)
            {
                dapBreakpoint = new()
                {
                    Line = (int)sourceSpan.StartLine + 1,
                    Column = (int)sourceSpan.StartColumn + 1,
                    EndLine = (int)sourceSpan.EndLine + 1,
                    EndColumn = (int)sourceSpan.EndColumn + 1,
                    Verified = true,
                };
            }
            else
            {
                dapBreakpoint = new()
                {
                    Line = (int)mappingRecord.OriginalPosition.Line + 1,
                    Column = (int)mappingRecord.OriginalPosition.Column + 1,
                    Verified = true,
                };
            }
            
            dapBreakpoints.Add(dapBreakpoint);
        }

        SetBreakpointsResponse response = new()
        {
            Breakpoints = dapBreakpoints
        };
        return response;
    }

    public Task<SetExceptionBreakpointsResponse> Handle(SetExceptionBreakpointsArguments request, CancellationToken cancellationToken)
    {
        return Task.FromResult(new SetExceptionBreakpointsResponse());
    }

    public Task<SetDataBreakpointsResponse> Handle(SetDataBreakpointsArguments request, CancellationToken cancellationToken)
    {
        return Task.FromResult(new SetDataBreakpointsResponse());
    }

    public Task<SetFunctionBreakpointsResponse> Handle(SetFunctionBreakpointsArguments request, CancellationToken cancellationToken)
    {
        return Task.FromResult(new SetFunctionBreakpointsResponse());
    }

    public async Task<BreakpointLocationsResponse> Handle(BreakpointLocationsArguments request, CancellationToken cancellationToken)
    {
        // Debug symbols are required for source (line:column) breakpoints
        var sourceMap = await symbolResolver.GetForFileAsync(request.Source, cancellationToken);
        if (sourceMap is null)
            return new BreakpointLocationsResponse
            {
                Breakpoints = []
            };
        
        PositionRecord requestedStartPosition = new(
            (uint)request.Line - 1,
            request.Column is not null
                ? (uint)request.Column.Value - 1
                : 0);
        
        Func<MappingRecord, bool> mapFilter;
        if (request.EndLine is not null)
        {
            PositionRecord requestedEndPosition = new(
                (uint)request.EndLine.Value - 1,
                request.EndColumn is not null
                    ? (uint)request.EndColumn.Value - 1
                    : 0);
            mapFilter = m => m.OriginalPosition is OriginalSpanRecord span
                ? span.Overlaps(requestedStartPosition, requestedEndPosition)
                : requestedStartPosition < m.OriginalPosition && m.OriginalPosition < requestedEndPosition;
        }
        else
        {
            mapFilter = m => m.OriginalPosition is OriginalSpanRecord span
                ? span.Contains(requestedStartPosition)
                : requestedStartPosition < m.OriginalPosition;
        }
        
        List<BreakpointLocation> dapBreakpointLocations = [];
        foreach (var availablePosition in sourceMap.Mappings.Where(mapFilter).Select(m => m.OriginalPosition))
        {
            BreakpointLocation dapBreakpointLocation;

            if (availablePosition is OriginalSpanRecord availableSpan)
            {
                dapBreakpointLocation = new()
                {
                    Line = (int)availableSpan.StartLine + 1,
                    Column = (int)availableSpan.StartColumn + 1,
                    EndLine = (int)availableSpan.EndLine + 1,
                    EndColumn = (int)availableSpan.EndColumn + 1,
                };
            }
            else
            {
                dapBreakpointLocation = new()
                {
                    Line = (int)availablePosition.Line + 1,
                    Column = (int)availablePosition.Column + 1
                };
            }
            
            dapBreakpointLocations.Add(dapBreakpointLocation);
        }

        return new BreakpointLocationsResponse
        {
            Breakpoints = dapBreakpointLocations
        };
    }
}
