using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using CapyRecorder.App.ViewModels;

namespace CapyRecorder.App.Views.Pages
{
    public partial class SupportPage : UserControl
    {
        private SupportViewModel _hooked;

        public SupportPage()
        {
            InitializeComponent();
            DataContextChanged += (_, _) => Hook();
            Loaded += (_, _) => ScrollToEnd();
            Unloaded += (_, _) => Unhook();
        }

        private void Hook()
        {
            Unhook();
            if (DataContext is SupportViewModel vm)
            {
                _hooked = vm;
                vm.Messages.CollectionChanged += OnMessagesChanged;
            }
        }

        private void Unhook()
        {
            if (_hooked != null) _hooked.Messages.CollectionChanged -= OnMessagesChanged;
            _hooked = null;
        }

        private void OnMessagesChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Add) ScrollToEnd();
        }

        private void ScrollToEnd()
        {
            try { Dispatcher.BeginInvoke(new System.Action(() => MessageScroll.ScrollToEnd())); }
            catch { /* 忽略 */ }
        }
    }
}
