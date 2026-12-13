using MVCAssignment.Models;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using System.Globalization;

namespace MVCAssignment;

public static class ReceiptPdf
{
    public static byte[] Create(Order order)
    {
        QuestPDF.Settings.License = LicenseType.Community;

        var now = DateTime.Now;
        var my = new CultureInfo("en-MY");
        var totalQty = order.Items.Sum(i => i.Quantity);

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(x => x.FontSize(11));

                page.Header().Column(col =>
                {
                    col.Item().Text($"E-Receipt for Order #{order.OrderId}").FontSize(20).Bold();
                    col.Item().Text($"{now:yyyy-MM-dd}, {now:HH:mm:ss}").FontColor(Colors.Grey.Darken1);
                });

                page.Content().PaddingVertical(15).Column(col =>
                {
                    col.Spacing(6);

                    col.Item().Text($"Dear {order.User.Username}, thank you for your order. Here are your details.");
                    col.Item().Text($"Customer: {order.User.Username}");
                    col.Item().Text($"Order date: {order.OrderDate.ToLocalTime():yyyy-MM-dd HH:mm}");
                    col.Item().Text($"Order type: {order.OrderType}");
                    col.Item().Text($"Queue number: {order.QueueNumber}");
                    col.Item().Text($"Payment method: {order.Payment?.PaymentMethod ?? "Unknown"}");
                    col.Item().Text($"Total amount to pay: {order.TotalAmount.ToString("C", my)}").Bold();

                    col.Item().PaddingTop(10).Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(3);
                            c.RelativeColumn(3);
                            c.RelativeColumn(2);
                            c.ConstantColumn(60);
                            c.RelativeColumn(2);
                        });

                        table.Header(h =>
                        {
                            h.Cell().BorderBottom(1).PaddingVertical(4).Text("Food item").Bold();
                            h.Cell().BorderBottom(1).PaddingVertical(4).Text("Notes").Bold();
                            h.Cell().BorderBottom(1).PaddingVertical(4).AlignRight().Text("Unit price").Bold();
                            h.Cell().BorderBottom(1).PaddingVertical(4).AlignRight().Text("Quantity").Bold();
                            h.Cell().BorderBottom(1).PaddingVertical(4).AlignRight().Text("Subtotal").Bold();
                        });

                        foreach (var item in order.Items)
                        {
                            var name = item.FoodItem?.Name ?? item.FoodItemId ?? "Item";
                            var note = string.IsNullOrWhiteSpace(item.Modifiers) ? "" : item.Modifiers;

                            // Food name with the food ID underneath
                            table.Cell().BorderBottom(0.5f).PaddingVertical(4).Column(c =>
                            {
                                c.Item().Text(name);
                                c.Item().Text(item.FoodItemId ?? "").FontSize(9).FontColor(Colors.Grey.Darken1);
                            });
                            table.Cell().BorderBottom(0.5f).PaddingVertical(4).Text(note);
                            table.Cell().BorderBottom(0.5f).PaddingVertical(4).AlignRight().Text(item.UnitPrice.ToString("C", my));
                            table.Cell().BorderBottom(0.5f).PaddingVertical(4).AlignRight().Text(item.Quantity.ToString());
                            table.Cell().BorderBottom(0.5f).PaddingVertical(4).AlignRight().Text((item.UnitPrice * item.Quantity).ToString("C", my));
                        }

                        // Totals row: "Total items" under Unit price, total quantity, total to pay
                        table.Cell().ColumnSpan(3).BorderTop(1).PaddingVertical(4).AlignRight().Text("Total items").Bold();
                        table.Cell().BorderTop(1).PaddingVertical(4).AlignRight().Text(totalQty.ToString()).Bold();
                        table.Cell().BorderTop(1).PaddingVertical(4).AlignRight().Text(order.TotalAmount.ToString("C", my)).Bold();
                    });
                });
            });
        }).GeneratePdf();
    }
}