namespace FF14Accessibility.Services;

public static partial class AccessibilityStrings
{
    public static string OptInventoryCategoryList => L(
        "Inventar als Kategorienliste", "Inventory as category list", "Инвентарь списком по категориям");

    public static string InventoryListTitle(int count) => L(
        $"Inventar, Kategorien: {count}", $"Inventory, categories: {count}", $"Инвентарь, категории: {count}");

    public static string InventoryListShortHelp => L(
        "0 öffnet die Kategorie. Plus zurück zu den Kategorien. Entf schließt.",
        "0 opens the category. Plus returns to the categories. Delete closes.",
        "0 открывает категорию. Плюс возвращает к категориям. Delete закрывает.");

    public static string InventoryListHelp => L(
        "Zuerst die Kategorien. 0 öffnet die Kategorie. Plus zurück zu den Kategorien. In der Kategorie: 2 und 8 oder 4 und 6 der vorige oder nächste Gegenstand, 7 und 9 die vorige oder nächste Kategorie, 5 die Beschreibung, 0 das Spielmenü des Gegenstands, beim Händler mit Verkaufen, Ende der letzte Gegenstand. Entf schließt das Inventar.",
        "Categories come first. 0 opens the category. Plus returns to the categories. Inside a category: 2 and 8 or 4 and 6 the previous or next item, 7 and 9 the previous or next category, 5 the description, 0 the item's game menu, at a vendor with Sell, End the last item. Delete closes the inventory.",
        "Сначала категории. 0 открывает категорию. Плюс возвращает к категориям. Внутри категории: 2 и 8 или 4 и 6 предыдущий или следующий предмет, 7 и 9 предыдущая или следующая категория, 5 описание, 0 игровое меню предмета, у торговца с продажей, End последний предмет. Delete закрывает инвентарь.");
}
