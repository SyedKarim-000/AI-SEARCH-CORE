using NPOI.XWPF.Extractor;
using NPOI.XWPF.UserModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace MyFirstAiChat.Service
{
    public sealed class DocumentTextExtractor
    {
        public string ExtractText(Stream stream, string fileName)
        {
            return Path.GetExtension(fileName).ToLowerInvariant() switch
            {
                ".pdf" => ExtractPdf(stream),
                ".docx" => ExtractDocx(stream),
                _ => throw new InvalidDataException("Only searchable PDF and DOCX files are supported. Convert legacy DOC files to DOCX first.")
            };
        }

        private static string ExtractPdf(Stream stream)
        {
            using var document = PdfDocument.Open(stream);
            return string.Join(
                Environment.NewLine,
                document.GetPages().Select(page => ContentOrderTextExtractor.GetText(page)));
        }

        private static string ExtractDocx(Stream stream)
        {
            using var document = new XWPFDocument(stream);
            var extractor = new XWPFWordExtractor(document);
            return extractor.Text;
        }
    }
}