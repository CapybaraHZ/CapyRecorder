using System.Windows;
using System.Windows.Controls;
using CapyRecorder.App.ViewModels;

namespace CapyRecorder.App.Views.Pages
{
    public partial class PurchasePage : UserControl
    {
        public PurchasePage()
        {
            InitializeComponent();
        }

        private void OnQrClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (DataContext is PurchaseViewModel vm)
            {
                vm.QrZoom = !vm.QrZoom;
                e.Handled = true;
            }
        }
    }
}
