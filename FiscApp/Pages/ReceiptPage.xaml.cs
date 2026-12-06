using FiscApp.ViewModels;

namespace FiscApp.Pages;

/// <summary>Shows one receipt photo full size. All logic is in ReceiptViewModel.</summary>
public partial class ReceiptPage : ContentPage
{
    public ReceiptPage(ReceiptViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
