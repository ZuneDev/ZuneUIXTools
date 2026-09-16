using System;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Iris.Debug.SourceMap;

namespace Microsoft.Iris.DecompXml;

internal class IrisXmlWriter : IDisposable
{
    private readonly IrisTextWriter _textWriter;
    private readonly XmlWriter _xmlWriter;
    private readonly XDocument _xDoc;
    private readonly SourceMapRecord _symbols;

    public IrisXmlWriter(XDocument xDoc, SourceMapRecord symbols)
    {
        _xDoc = xDoc;
        _symbols = symbols;

        _textWriter = new();
        _xmlWriter = XmlWriter.Create(_textWriter, new XmlWriterSettings
        {
            Indent = true,
            NamespaceHandling = NamespaceHandling.OmitDuplicates,
            Encoding = Encoding.UTF8,
        });
    }

    public void Dispose() => _xmlWriter.Dispose();

    public string WriteToString()
    {
        Write();
        return _textWriter.ToString();
    }

    private void Write()
    {
        if (_symbols is null)
        {
            // If we're not generating symbols, there's no reason to use our custom implementation.
            _xDoc.WriteTo(_xmlWriter);
            _xmlWriter.Flush();
            return;
        }

        _xmlWriter.WriteStartDocument();

        foreach (var node in _xDoc.Nodes())
            WriteXObject(node);

        _xmlWriter.WriteEndDocument();
        _xmlWriter.Flush();
    }

    private void WriteXObject(XObject obj)
    {
        _xmlWriter.Flush();
        var documentStartPos = _textWriter.Position;

        if (obj is XElement element)
        {
            _xmlWriter.WriteStartElement(element.Name.LocalName, element.Name.NamespaceName);

            foreach (var attribute in element.Attributes())
                WriteXObject(attribute);

            foreach (var childNode in element.Nodes())
                WriteXObject(childNode);

            _xmlWriter.WriteEndElement();
        }
        else if (obj is XIrisScriptContent scriptElement)
        {
            var scriptContentStartPosition = _textWriter.Position with
            {
                // Account for the fact we haven't written the opening CDATA tag and newline yet
                Line = _textWriter.Position.Line + 1,
                Column = 0
            };
            UpdateSymbolMappings(scriptElement, scriptContentStartPosition);
            _xmlWriter.WriteCData(scriptElement.Value);
        }
        else if (obj is XCData cdata)
        {
            _xmlWriter.WriteCData(cdata.Value);
        }
        else if (obj is XAttribute attribute)
        {
            _xmlWriter.WriteStartAttribute(null, attribute.Name.LocalName, attribute.Name.NamespaceName);

            if (attribute is IHasSyntax attributeWithSyntax)
            {
                _xmlWriter.Flush();
                var attributeValueStartPosition = _textWriter.Position with
                {
                    // Account for the fact we haven't written the opening double quote yet
                    Column = _textWriter.Position.Column + 1
                };
                UpdateSymbolMappings(attributeWithSyntax, attributeValueStartPosition);
            }
            
            _xmlWriter.WriteString(attribute.Value);
            _xmlWriter.WriteEndAttribute();
        }

        var offset = obj.GetOffset();
        if (offset is null)
            return;
        
        _xmlWriter.Flush();
        var documentEndPos = _textWriter.Position;

        _symbols.Mappings.AddSpan(
            0, offset.Value,
            documentStartPos, documentEndPos, SourceRecord);
    }

    private void UpdateSymbolMappings(IHasSyntax nodeWithSyntax, PositionRecord currentXmlPosition)
    {
        foreach (var node in nodeWithSyntax.Syntax.GetAnnotatedNodes(UIBOffsetAnnotation.Kind))
        {
            var scriptOffset = node.GetOffset();
            if (scriptOffset is null)
                continue;

            var roslynSpan = node.GetLocation().GetLineSpan().Span;
            var sourceStartLine = roslynSpan.Start.Line + currentXmlPosition.Line;
            var sourceEndLine = roslynSpan.End.Line + currentXmlPosition.Line;
            
            var sourceStartColumn = roslynSpan.Start.Character
                + currentXmlPosition.Column + nodeWithSyntax.StartColumnAdjustment;

            var sourceEndColumn = (long)roslynSpan.End.Character + nodeWithSyntax.LengthAdjustment;
            if (sourceStartLine == sourceEndLine)
                sourceEndColumn += currentXmlPosition.Column;
                
            _symbols.Mappings.AddSpan(0, scriptOffset.Value,
                (uint)sourceStartLine, (uint)sourceStartColumn,
                (uint)sourceEndLine, (uint)sourceEndColumn,
                SourceRecord);
        }
    }

    private SourceRecord SourceRecord => _symbols.Sources.FirstOrDefault();
}
