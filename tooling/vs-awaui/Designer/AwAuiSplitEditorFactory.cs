using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.TextManager.Interop;

namespace AwAUI.VisualStudio.Designer
{
    /// <summary>
    /// Registers the WPF XAML Designer-style Split Editor for <c>.awaui</c> files.
    /// Double-clicking any <c>.awaui</c> in Solution Explorer opens <see cref="AwAuiSplitEditorPane"/>
    /// with a real VS <see cref="IVsCodeWindow"/> + live WPF <see cref="AwAuiDesignSurface"/>.
    /// </summary>
    [Guid(EditorFactoryGuidString)]
    public sealed class AwAuiSplitEditorFactory : IVsEditorFactory, IDisposable
    {
        public const string EditorFactoryGuidString = "2f4a8e91-3b7d-4e21-8c65-91d4a7b2e033";

        readonly AwAuiPackage _package;
        ServiceProvider? _vsServiceProvider;

        public AwAuiSplitEditorFactory(AwAuiPackage package)
        {
            _package = package ?? throw new ArgumentNullException(nameof(package));
        }

        public int SetSite(Microsoft.VisualStudio.OLE.Interop.IServiceProvider psp)
        {
            _vsServiceProvider = new ServiceProvider(psp);
            return VSConstants.S_OK;
        }

        public int MapLogicalView(ref Guid rguidLogicalView, out string? pbstrPhysicalView)
        {
            pbstrPhysicalView = null;
            if (rguidLogicalView == VSConstants.LOGVIEWID_Primary
                || rguidLogicalView == VSConstants.LOGVIEWID_Designer
                || rguidLogicalView == VSConstants.LOGVIEWID_TextView
                || rguidLogicalView == VSConstants.LOGVIEWID_Code)
            {
                return VSConstants.S_OK;
            }
            return VSConstants.E_NOTIMPL;
        }

        public int CreateEditorInstance(
            uint grfCreateDoc,
            string pszMkDocument,
            string pszPhysicalView,
            IVsHierarchy pvHier,
            uint itemid,
            IntPtr punkDocDataExisting,
            out IntPtr ppunkDocView,
            out IntPtr ppunkDocData,
            out string pbstrEditorCaption,
            out Guid pguidCmdUI,
            out int pgrfCDW)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ppunkDocView = IntPtr.Zero;
            ppunkDocData = IntPtr.Zero;
            pbstrEditorCaption = string.Empty;
            pguidCmdUI = new Guid(EditorFactoryGuidString);
            pgrfCDW = 0;

            if ((grfCreateDoc & (VSConstants.CEF_OPENFILE | VSConstants.CEF_SILENT)) == 0)
                return VSConstants.E_INVALIDARG;

            IVsTextLines? textBuffer = null;
            if (punkDocDataExisting == IntPtr.Zero)
            {
                Guid clsidBuffer = typeof(VsTextBufferClass).GUID;
                Guid iidBuffer = typeof(IVsTextLines).GUID;
                textBuffer = (IVsTextLines)_package.CreateInstance(ref clsidBuffer, ref iidBuffer, typeof(IVsTextLines));
                if (textBuffer is IObjectWithSite ows && _vsServiceProvider is not null)
                {
                    ows.SetSite(_vsServiceProvider.GetService(typeof(Microsoft.VisualStudio.OLE.Interop.IServiceProvider)));
                }
            }
            else
            {
                object existing = Marshal.GetObjectForIUnknown(punkDocDataExisting);
                textBuffer = existing as IVsTextLines;
                if (textBuffer is null)
                    return VSConstants.VS_E_INCOMPATIBLEDOCDATA;
            }

            if (textBuffer is null)
                return VSConstants.E_FAIL;

            Guid clsidCodeWin = typeof(VsCodeWindowClass).GUID;
            Guid iidCodeWin = typeof(IVsCodeWindow).GUID;
            var codeWindow = (IVsCodeWindow)_package.CreateInstance(ref clsidCodeWin, ref iidCodeWin, typeof(IVsCodeWindow));
            ErrorHandler.ThrowOnFailure(codeWindow.SetBuffer(textBuffer));

            var splitPane = new AwAuiSplitEditorPane(_package, pszMkDocument, textBuffer, codeWindow);

            ppunkDocView = Marshal.GetIUnknownForObject(splitPane);
            ppunkDocData = Marshal.GetIUnknownForObject(textBuffer);
            pbstrEditorCaption = " [Design]";
            return VSConstants.S_OK;
        }

        public int Close() => VSConstants.S_OK;

        public void Dispose()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _vsServiceProvider?.Dispose();
            _vsServiceProvider = null;
        }
    }
}
