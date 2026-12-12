using System;
using System.Windows;
using System.Windows.Controls;

namespace CapyRecorder.App.Views.Pages
{
    public partial class RecordPage : UserControl
    {
        public RecordPage()
        {
            InitializeComponent();
            Loaded += (_, _) => ResizePreview();
        }

        private void OnPreviewSizeChanged(object sender, SizeChangedEventArgs e) => ResizePreview();

        /// <summary>预览框固定 16:9：宽度决定高度，并留出下方状态行与提示卡的空间。</summary>
        private void ResizePreview()
        {
            try
            {
                if (PreviewHost == null || ActualWidth <= 0) return;
                var width = ActualWidth - 388 - 16;
                if (width <= 0) return;
                var byRatio = width * 9.0 / 16.0;
                var maxByHeight = Math.Max(160, ActualHeight - 12 - 44 - 120 - 80 - 12);
                PreviewHost.Height = Math.Round(Math.Min(Math.Min(byRatio, maxByHeight), 460));
            }
            catch
            {
                // 尺寸计算失败不阻断显示
            }
        }
    }
}
