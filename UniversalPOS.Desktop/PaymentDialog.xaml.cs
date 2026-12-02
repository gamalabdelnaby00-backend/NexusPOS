using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Desktop
{
    public partial class PaymentDialog : Window
    {
        private readonly RegisterPaymentService _registerPaymentService;
        private readonly int _saleId;
        private readonly decimal _invoiceTotal;
        private readonly decimal _paidAmount;

        public PaymentDialog(int saleId, decimal invoiceTotal, decimal paidAmount, RegisterPaymentService registerPaymentService)
        {
            InitializeComponent();
            FlowDirection = AppLanguage.Direction;

            _saleId = saleId;
            _invoiceTotal = invoiceTotal;
            _paidAmount = paidAmount;
            _registerPaymentService = registerPaymentService;

            InvoiceNumberTextBlock.Text = string.Format(AppLanguage.R("Pay_InvoiceNo"), saleId);
            InvoiceTotalTextBlock.Text = string.Format(AppLanguage.R("Pay_Money"), invoiceTotal.ToString("N2"));

            PrimaryPaymentMethodComboBox.ItemsSource = Enum.GetValues<PaymentMethod>();
            SecondaryPaymentMethodComboBox.ItemsSource = Enum.GetValues<PaymentMethod>();
            // The selected value stays the enum; only its displayed name is localized.
            PrimaryPaymentMethodComboBox.ItemTemplate = MethodTemplate();
            SecondaryPaymentMethodComboBox.ItemTemplate = MethodTemplate();
            PrimaryPaymentMethodComboBox.SelectionChanged += PrimaryPaymentMethodComboBox_SelectionChanged;

            UpdatePaymentInstructions();

            PrimaryPaymentMethodComboBox.SelectedItem = PaymentMethod.Cash;
            SecondaryPaymentMethodComboBox.SelectedItem = PaymentMethod.InstaPay;

            PrimaryPaymentAmountTextBox.Text = OutstandingBalance.ToString("F2");
            SecondaryPaymentAmountTextBox.Text = "0.00";

            PrimaryPaymentAmountTextBox.TextChanged += PaymentAmountTextBox_TextChanged;
            SecondaryPaymentAmountTextBox.TextChanged += PaymentAmountTextBox_TextChanged;

            UpdateBalance();
        }

        private sealed class MethodNameConverter : System.Windows.Data.IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
                value is PaymentMethod method ? AppLanguage.R("Pay_Method_" + method) : string.Empty;

            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
                throw new NotSupportedException();
        }

        private static DataTemplate MethodTemplate()
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding { Converter = new MethodNameConverter() });
            return new DataTemplate { VisualTree = text };
        }

        private decimal OutstandingBalance => _invoiceTotal - _paidAmount;

        private void EnableSplitPaymentCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (SecondaryPaymentPanel is null)
                return;

            bool isSplitPayment = EnableSplitPaymentCheckBox.IsChecked == true;

            SecondaryPaymentPanel.Visibility = isSplitPayment ? Visibility.Visible : Visibility.Collapsed;

            if (isSplitPayment)
            {
                decimal firstAmount = Math.Round(OutstandingBalance / 2, 2);
                PrimaryPaymentAmountTextBox.Text = firstAmount.ToString("F2");
                SecondaryPaymentAmountTextBox.Text = (OutstandingBalance - firstAmount).ToString("F2");
            }
            else
            {
                PrimaryPaymentAmountTextBox.Text = OutstandingBalance.ToString("F2");
                SecondaryPaymentAmountTextBox.Text = "0.00";
            }

            UpdateBalance();
        }

        private void PaymentAmountTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateBalance();
        }

        private void UpdateBalance()
        {
            if (OutstandingBalanceTextBlock is null)
                return;

            decimal firstAmount = ParseAmount(PrimaryPaymentAmountTextBox.Text);
            decimal secondAmount = EnableSplitPaymentCheckBox.IsChecked == true ? ParseAmount(SecondaryPaymentAmountTextBox.Text) : 0m;

            decimal remaining = OutstandingBalance - firstAmount - secondAmount;

            OutstandingBalanceTextBlock.Text = string.Format(AppLanguage.R("Pay_Money"), remaining.ToString("N2"));
            OutstandingBalanceTextBlock.Foreground = remaining < 0 ? System.Windows.Media.Brushes.Red : System.Windows.Media.Brushes.DarkSlateBlue;

            PaymentValidationTextBlock.Text = remaining < 0 ? AppLanguage.R("Pay_ExceedsBalance") : string.Empty;
        }

        private static decimal ParseAmount(string? text)
        {
            return decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out decimal amount) ? amount : 0m;
        }

        private async void ConfirmPaymentButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (OutstandingBalance <= 0)
                    throw new InvalidOperationException(AppLanguage.R("Pay_NoOutstanding"));

                if (PrimaryPaymentMethodComboBox.SelectedItem is not PaymentMethod primaryMethod)
                    throw new InvalidOperationException(AppLanguage.R("Pay_SelectPrimary"));

                decimal primaryAmount = ParseAmount(PrimaryPaymentAmountTextBox.Text);

                string? primaryWalletProvider = primaryMethod == PaymentMethod.EWallet ? GetSelectedWalletProvider(): null;

                if (primaryMethod == PaymentMethod.EWallet && string.IsNullOrWhiteSpace(primaryWalletProvider))
                {
                    throw new InvalidOperationException(AppLanguage.R("Pay_SelectWallet"));
                }


                if (primaryAmount <= 0)
                    throw new InvalidOperationException(AppLanguage.R("Pay_PrimaryPositive"));

                if (primaryAmount > OutstandingBalance)
                    throw new InvalidOperationException(AppLanguage.R("Pay_PaymentExceeds"));

                ConfirmPaymentButton.IsEnabled = false;

                if (EnableSplitPaymentCheckBox.IsChecked == true)
                {
                    if (SecondaryPaymentMethodComboBox.SelectedItem is not PaymentMethod secondaryMethod)
                        throw new InvalidOperationException(AppLanguage.R("Pay_SelectSecondary"));

                    if (primaryMethod == secondaryMethod)
                        throw new InvalidOperationException(AppLanguage.R("Pay_DifferentMethods"));

                    decimal secondaryAmount = ParseAmount(SecondaryPaymentAmountTextBox.Text);

                    string? secondaryWalletProvider = secondaryMethod == PaymentMethod.EWallet ? GetSelectedWalletProvider() : null;

                    if (secondaryMethod == PaymentMethod.EWallet && string.IsNullOrWhiteSpace(secondaryWalletProvider))
                    {
                        throw new InvalidOperationException(AppLanguage.R("Pay_SelectWallet"));
                    }


                    if (secondaryAmount <= 0)
                        throw new InvalidOperationException(AppLanguage.R("Pay_SecondaryPositive"));

                    if (primaryAmount + secondaryAmount > OutstandingBalance)
                        throw new InvalidOperationException(AppLanguage.R("Pay_TotalExceeds"));

                    await _registerPaymentService.ExecuteSplitPaymentAsync(_saleId, primaryAmount, primaryMethod, secondaryAmount, secondaryMethod, primaryWalletProvider, secondaryWalletProvider);
                }
                else
                {
                    await _registerPaymentService.ExecuteAsync(_saleId, primaryAmount, primaryMethod, primaryWalletProvider);
                }

                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, AppLanguage.R("Pay_ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                ConfirmPaymentButton.IsEnabled = true;
            }
        }
        private void PrimaryPaymentMethodComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdatePaymentInstructions();
        }


        private void UpdatePaymentInstructions()
        {
            if (PrimaryPaymentMethodComboBox.SelectedItem is not PaymentMethod method)
                return;

            // Show wallet providers only for EWallet
            WalletProviderPanel.Visibility = method == PaymentMethod.EWallet ? Visibility.Visible : Visibility.Collapsed;

            // Load the selected payment method logo
            string? imagePath = method switch
            {
                PaymentMethod.Cash => "Images/Cash.png",
                PaymentMethod.Card => "Images/Card.png",
                PaymentMethod.InstaPay => "Images/InstaPay.png",
                PaymentMethod.EWallet => "Images/EWallet.png",
                _ => null
            };

            if (imagePath is null)
            {
                PaymentLogo.Source = null;
            }
            else
            {
                var imageUri = new Uri($"/UniversalPOS.Desktop;component/{imagePath}", UriKind.Relative);

                PaymentLogo.Source = new System.Windows.Media.Imaging.BitmapImage(imageUri);
            }

            // Update payment instructions
            switch (method)
            {
                case PaymentMethod.Cash:
                    PaymentInstructionsTitle.Text = AppLanguage.R("Pay_Cash_Title");
                    PaymentInstructionsText.Text = AppLanguage.R("Pay_Cash_Text");
                    break;

                case PaymentMethod.Card:
                    PaymentInstructionsTitle.Text = AppLanguage.R("Pay_Card_Title");
                    PaymentInstructionsText.Text = AppLanguage.R("Pay_Card_Text");
                    break;

                case PaymentMethod.InstaPay:
                    PaymentInstructionsTitle.Text = AppLanguage.R("Pay_Insta_Title");
                    PaymentInstructionsText.Text = AppLanguage.R("Pay_Insta_Text");
                    break;

                case PaymentMethod.EWallet:
                    PaymentInstructionsTitle.Text = AppLanguage.R("Pay_Wallet_Title");
                    PaymentInstructionsText.Text = AppLanguage.R("Pay_Wallet_Text");
                    break;
            }
        }
        private string? GetSelectedWalletProvider()
        {
            if (WalletProviderComboBox.SelectedItem is ComboBoxItem item)
                return item.Content?.ToString();

            return null;
        }

    }
}
