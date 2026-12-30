using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;

namespace OpenSkydive;

// Produce one self-contained OOXML document. Both the file and its single
// embedded image come from this operation, never from a directory search.
internal static class CaptureDocument
{
    internal static WorkflowOutput Save(BitmapSource pixels, CancellationToken ct, string? directory=null)
    {
        ct.ThrowIfCancellationRequested();
        int width=pixels.PixelWidth, height=pixels.PixelHeight;
        if (width<1 || height<1 || (long)width*height>48000000)
            throw new InvalidOperationException(UiLang.Pick("截图尺寸超出范围。","Invalid screenshot size."));
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Documents","OpenSkydive");
        var parent=new DirectoryInfo(directory);
        while (!parent.Exists && parent.Parent!=null) parent=parent.Parent;
        if (!OutputStamp.SafeDirectory(parent.FullName) ||
            !OutputStamp.SafeDirectory(Directory.CreateDirectory(directory).FullName))
            throw new IOException(UiLang.Pick("无法使用本地文档目录。","The local document folder is unavailable."));

        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(pixels));
        using var png=new MemoryStream();
        encoder.Save(png);
        ct.ThrowIfCancellationRequested();
        var name=$"Capture-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
        var path=Path.Combine(directory,name+".docx");
        var temp=Path.Combine(directory,name+".tmp");
        bool created=false;
        try
        {
            byte[] digest;
            using (var file=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
            {
                created=true;
                Write(file,png,width,height);
                ct.ThrowIfCancellationRequested();
                file.Position=0;
                using (var zip=new ZipArchive(file,ZipArchiveMode.Read,leaveOpen:true))
                {
                    var image=zip.GetEntry("word/media/capture.png") ?? throw new InvalidDataException();
                    using var stream=image.Open();
                    png.Position=0;
                    if (image.Length!=png.Length ||
                        !SHA256.HashData(stream).AsSpan().SequenceEqual(SHA256.HashData(png)))
                        throw new InvalidDataException("Invalid embedded screenshot.");
                }
                file.Position=0;
                digest=SHA256.HashData(file);
            }
            var stamp=OutputStamp.Read(temp,true) ?? throw new IOException("Could not verify document.");
            ct.ThrowIfCancellationRequested();
            File.Move(temp,path,overwrite:false);
            created=false;
            var output=new WorkflowOutput(path,"document",stamp,true,digest);
            output.Verify();
            return output;
        }
        finally
        {
            if (created) File.Delete(temp);
        }
    }

    static void Write(Stream file, MemoryStream png, int width, int height)
    {
        // A4 in twips, half-inch margins and room for the paragraph baseline.
        bool landscape=width>height;
        int pageW=landscape ? 16838 : 11906, pageH=landscape ? 11906 : 16838;
        double scale=635*Math.Min((pageW-1440d)/width,(pageH-1800d)/height);
        long cx=(long)(width*scale), cy=(long)(height*scale);
        using var zip=new ZipArchive(file,ZipArchiveMode.Create,leaveOpen:true);
        void Xml(string name,string xml)
        {
            using var part=zip.CreateEntry(name).Open();
            part.Write(Encoding.UTF8.GetBytes(xml));
        }
        Xml("[Content_Types].xml","""
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="png" ContentType="image/png"/>
              <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
              <Override PartName="/word/settings.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml"/>
            </Types>
            """);
        Xml("_rels/.rels","""
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
            </Relationships>
            """);
        Xml("word/_rels/document.xml.rels","""
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/capture.png"/>
              <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings" Target="settings.xml"/>
            </Relationships>
            """);
        Xml("word/settings.xml","""
            <w:settings xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:compat><w:compatSetting w:name="compatibilityMode" w:uri="http://schemas.microsoft.com/office/word" w:val="15"/></w:compat>
            </w:settings>
            """);
        Xml("word/document.xml",$"""
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"
                xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"
                xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"
                xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"
                xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture">
              <w:body>
                <w:p><w:pPr><w:spacing w:before="0" w:after="0"/><w:jc w:val="center"/></w:pPr>
                  <w:r><w:drawing><wp:inline>
                    <wp:extent cx="{cx}" cy="{cy}"/><wp:docPr id="1" name="Screenshot"/>
                    <a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/picture">
                      <pic:pic>
                        <pic:nvPicPr><pic:cNvPr id="1" name="capture.png"/><pic:cNvPicPr/></pic:nvPicPr>
                        <pic:blipFill><a:blip r:embed="rId1"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>
                        <pic:spPr>
                          <a:xfrm><a:off x="0" y="0"/><a:ext cx="{cx}" cy="{cy}"/></a:xfrm>
                          <a:prstGeom prst="rect"><a:avLst/></a:prstGeom>
                        </pic:spPr>
                      </pic:pic>
                    </a:graphicData></a:graphic>
                  </wp:inline></w:drawing></w:r>
                </w:p>
                <w:sectPr>
                  <w:pgSz w:w="{pageW}" w:h="{pageH}" w:orient="{(landscape ? "landscape" : "portrait")}"/>
                  <w:pgMar w:top="720" w:right="720" w:bottom="720" w:left="720" w:header="0" w:footer="0" w:gutter="0"/>
                </w:sectPr>
              </w:body>
            </w:document>
            """);
        using var image=zip.CreateEntry("word/media/capture.png",CompressionLevel.NoCompression).Open();
        png.WriteTo(image);
    }
}
