
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Infrastructure.Data;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

public sealed partial class CategoryManagementWindow : Window
{
    private readonly AppDbContext _db;
    private readonly bool _ar;

    private CategoryRow? _selected;
    private List<CategoryRow> _rows = new();

    private static string Msg(Exception ex) => Api.ApiMode.IsEnabled ? Api.ApiErrors.ToUserMessage(ex) : CatalogFactory.ToUserMessage(ex);

    private readonly FormValidator _form = new();

    public CategoryManagementWindow(AppDbContext db)
    {
        InitializeComponent();
        FlowDirection = AppLanguage.Direction;

        _db = db;

        _ar = LocalizationManager.Current.LanguageCode
            .StartsWith("ar", StringComparison.OrdinalIgnoreCase);

        // the category name is required: the red * and the message appear only when saving with it empty
        var nameLabel = (NameTextBox.Parent as Panel)?.Children.OfType<TextBlock>().FirstOrDefault();
        _form.Require(NameTextBox, _ar ? "اسم التصنيف مطلوب." : "The category name is required.", nameLabel);

        Loaded += (_, _) => LoadCategories();
    }

    private async void LoadCategories(int? selectId = null)
    {
        List<CategoryRow> categories;
        try
        {
            categories = Api.ApiMode.IsEnabled
                ? (await Api.ApiMode.Client.GetAsync<List<CategoryRow>>("api/categories") ?? new List<CategoryRow>()).OrderBy(c => c.Name).ToList()
                : _db.Categories
                    .AsNoTracking()
                    .OrderBy(c => c.Name)
                    .Select(c => new CategoryRow
                    {
                        Id = c.Id,
                        Name = c.Name,
                        Code = c.Code,
                        IsActive = c.IsActive,
                        ProductCount = _db.Products.Count(
                            p => p.CategoryId == c.Id)
                    })
                    .ToList();
        }
        catch (Exception ex)
        {
            Warn((_ar ? "تعذر تحميل التصنيفات: " : "Could not load the categories: ") + Msg(ex));
            return;
        }

        _rows = categories;

        CategoriesGrid.ItemsSource = categories;

        CountTextBlock.Text = _ar
            ? $"عدد التصنيفات: {categories.Count}"
            : $"Categories: {categories.Count}";

        if (selectId.HasValue)
        {
            CategoriesGrid.SelectedItem = categories
                .FirstOrDefault(c => c.Id == selectId.Value);
        }
    }

    private void CategoriesGrid_SelectionChanged(
        object sender, SelectionChangedEventArgs e)
    {
        if (CategoriesGrid.SelectedItem is not CategoryRow row)
            return;

        SelectCategory(row.Id);
    }

    private void SelectCategory(int id)
    {
        _selected = _rows.FirstOrDefault(c => c.Id == id);

        if (_selected is null)
            return;

        NameTextBox.Text = _selected.Name;
        CodeTextBox.Text = _selected.Code ?? string.Empty;
    }

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        SaveCategory(update: false);
    }

    private void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        SaveCategory(update: true);
    }

    /// <summary>The permission is checked here as well as by the buttons, so the change cannot happen without it.</summary>
    private bool Permitted(string code)
    {
        var checker = App.Services.GetRequiredService<UniversalPOS.Application.Security.PermissionChecker>();
        if (checker.HasPermission(code)) return true;
        MessageBox.Show(AppLanguage.R("Main_YouDoNotHavePermission"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private async void SaveCategory(bool update)
    {
        if (!Permitted(update ? UniversalPOS.Application.Security.PermissionCodes.Categories.Edit
                              : UniversalPOS.Application.Security.PermissionCodes.Categories.Create)) return;
        try
        {
            string name = NameTextBox.Text.Trim();

            string? code = string.IsNullOrWhiteSpace(CodeTextBox.Text)
                ? null
                : CodeTextBox.Text.Trim();

            if (!_form.Validate())
                return;

            if (update && _selected is null)
            {
                Warn(_ar
                    ? "حدد تصنيفًا من الجدول أولًا."
                    : "Select a category first.");
                return;
            }

            // Duplicate names/codes, permissions and the audit entry are handled by the service (on the server in API mode).
            int id;

            if (Api.ApiMode.IsEnabled)
            {
                if (update)
                {
                    id = _selected!.Id;
                    await Api.ApiMode.Client.PutAsync($"api/categories/{id}", new { name, code });
                }
                else
                {
                    id = (await Api.ApiMode.Client.PostAsync<CategoryRow>("api/categories", new { name, code }))?.Id ?? 0;
                }
            }
            else
            {
                var catalog = CatalogFactory.For(_db);
                if (update)
                {
                    id = _selected!.Id;
                    await catalog.UpdateCategoryAsync(id, name, code);
                }
                else
                {
                    id = (await catalog.AddCategoryAsync(name, code)).Id;
                }
            }

            LoadCategories(id);

            if (!update)
                ClearFields();

            Warn(update
                ? (_ar ? "تم حفظ التعديلات بنجاح." : "Changes saved successfully.")
                : (_ar ? "تمت إضافة التصنيف بنجاح." : "Category added successfully."),
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            Warn(
                (_ar ? "تعذر حفظ التصنيف: " : "Could not save category: ")
                + Msg(ex));
        }
    }

    private void EditRowButton_Click(
        object sender, RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.Tag is not CategoryRow row)
            return;

        CategoriesGrid.SelectedItem = row;
        SelectCategory(row.Id);
        NameTextBox.Focus();
    }

    private async void ToggleRowButton_Click(
        object sender, RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.Tag is not CategoryRow row)
            return;

        if (!Permitted(UniversalPOS.Application.Security.PermissionCodes.Categories.Deactivate)) return;

        SelectCategory(row.Id);

        if (_selected is null)
            return;

        string action = _selected.IsActive
            ? (_ar ? "تعطيل" : "deactivate")
            : (_ar ? "تفعيل" : "activate");

        var result = MessageBox.Show(
            this,
            _ar
                ? $"هل تريد {action} التصنيف «{_selected.Name}»؟"
                : $"Do you want to {action} category '{_selected.Name}'?",
            Title,
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
            return;

        try
        {
            int id = _selected.Id;

            if (Api.ApiMode.IsEnabled)
                await Api.ApiMode.Client.PostAsync($"api/categories/{id}/{(_selected.IsActive ? "deactivate" : "activate")}");
            else
                await CatalogFactory.For(_db).SetCategoryActiveAsync(id, !_selected.IsActive);
            LoadCategories(id);
        }
        catch (Exception ex)
        {
            Warn(
                (_ar
                    ? "تعذر تغيير حالة التصنيف: "
                    : "Could not change category status: ")
                + Msg(ex));
        }
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        _form.Clear();
        ClearFields();
    }

    private void ClearFields()
    {
        _selected = null;
        CategoriesGrid.SelectedItem = null;
        NameTextBox.Clear();
        CodeTextBox.Clear();
    }

    private void Warn(
        string message,
        MessageBoxImage image = MessageBoxImage.Warning)
    {
        MessageBox.Show(
            this,
            message,
            Title,
            MessageBoxButton.OK,
            image);
    }

    private sealed class CategoryRow
    {
        public int Id { get; init; }

        public string Name { get; init; } = string.Empty;

        public string? Code { get; init; }

        public bool IsActive { get; init; }

        public int ProductCount { get; init; }
    }
}
