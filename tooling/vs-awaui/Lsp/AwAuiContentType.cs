using System.ComponentModel.Composition;
using Microsoft.VisualStudio.LanguageServer.Client;
using Microsoft.VisualStudio.Utilities;

namespace AwAUI.VisualStudio.Lsp
{
    /// <summary>
    /// Registers the <c>.awaui</c> content type deriving from <c>code</c> + <c>LSP</c>
    /// (intentionally NOT <c>html</c>/<c>xml</c> so VS HTML validators never emit false errors on @foreach/@code).
    /// </summary>
    internal static class AwAuiContentType
    {
        public const string Name = "awaui";

        [Export]
        [Name(Name)]
        [BaseDefinition(CodeRemoteContentDefinition.CodeRemoteContentTypeName)]
        [BaseDefinition("code")]
        internal static ContentTypeDefinition? Definition = null;

        [Export]
        [FileExtension(".awaui")]
        [ContentType(Name)]
        internal static FileExtensionToContentTypeDefinition? Extension = null;
    }
}
