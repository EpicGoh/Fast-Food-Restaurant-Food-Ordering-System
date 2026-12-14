using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MVCAssignment.Models;
using System.Globalization;
using System.Net.Mail;
using Stripe.Checkout;

namespace MVCAssignment.Controllers;

[Authorize(Roles = "Member,Admin")]
public class OrderController(DB db, Helper hp, IConfiguration config) : Controller
{
    private const int MaxQuantity = 10;
    private static readonly string[] OrderTypes = ["Eat-in", "Takeout"];
    private static readonly string[] OrderStatuses = ["Preparing", "Ready", "Completed"];
    private static readonly string[] PaymentStatuses = ["Pending", "Paid", "Failed"];

    // GET: Order/Checkout
    [HttpGet]
    [Authorize(Roles = "Member")]
    public async Task<IActionResult> Checkout(
        CancellationToken cancellationToken)
    {
        var cart = hp.GetCart();

        if (cart.Count == 0)
            return RedirectToAction("ShoppingCart", "Cart");

        var m = await db.FoodItems
            .AsNoTracking()
            .Include(item => item.Photos)
            .Where(item => cart.Keys.Contains(item.Id!))
            .ToListAsync(cancellationToken);

        if (m.Count != cart.Count)
        {
            TempData["Error"] = "One or more food items in your cart are unavailable.";
            return RedirectToAction("ShoppingCart", "Cart");
        }

        ViewBag.Cart = cart;
        ViewBag.Modifiers = HttpContext.Session.Get<Dictionary<string, string>>("CartModifiers") ?? [];

        ViewBag.Total = m.Sum(item => item.Price * cart[item.Id!]);

        return View(m);
    }

    // POST: Order/MakePayment
    [HttpPost]
    [Authorize(Roles = "Member")]
    public async Task<IActionResult> MakePayment(
        string paymentMethod,
        string orderType = "Takeout",
        CancellationToken cancellationToken = default)
    {
        if (orderType is not ("Eat-in" or "Takeout"))
            return BadRequest("Order type must be Eat-in or Takeout.");

        if (paymentMethod is not ("Cash" or "Card" or "E-Wallet"))
            return BadRequest("Choose a valid payment method.");

        // Cash / E-Wallet: create the order straight away
        if (paymentMethod != "Card")
            return await PlaceOrder(paymentMethod, orderType, cancellationToken);

        // Card: send the customer to Stripe first. No order is created yet.
        var cart = hp.GetCart();

        if (cart.Count == 0)
            return RedirectToAction("ShoppingCart", "Cart");

        var products = await db.FoodItems
            .AsNoTracking()
            .Where(item => cart.Keys.Contains(item.Id!))
            .ToListAsync(cancellationToken);

        if (products.Count != cart.Count)
        {
            TempData["Error"] = "One or more food items in your cart are unavailable.";
            return RedirectToAction("ShoppingCart", "Cart");
        }

        try
        {
            Stripe.StripeConfiguration.ApiKey = config["Stripe:SecretKey"];

            var options = new SessionCreateOptions
            {
                Mode = "payment",
                SuccessUrl = Url.Action(nameof(CardSuccess), "Order", null, Request.Scheme)
                             + "?session_id={CHECKOUT_SESSION_ID}",
                CancelUrl = Url.Action(nameof(CardCancel), "Order", null, Request.Scheme),
                LineItems = products.Select(p => new SessionLineItemOptions
                {
                    Quantity = cart[p.Id!],
                    PriceData = new SessionLineItemPriceDataOptions
                    {
                        Currency = "myr",
                        UnitAmount = (long)Math.Round(p.Price * 100),
                        ProductData = new SessionLineItemPriceDataProductDataOptions
                        {
                            Name = p.Name
                        }
                    }
                }).ToList()
            };

            var session = await new SessionService()
                .CreateAsync(options, cancellationToken: cancellationToken);

            // Remember this payment so the return trip can be checked
            HttpContext.Session.SetString("StripeSessionId", session.Id);
            HttpContext.Session.SetString("PendingOrderType", orderType);

            return Redirect(session.Url);
        }
        catch (Stripe.StripeException)
        {
            TempData["PaymentError"] = "Could not start the card payment. Please try again.";
            return RedirectToAction(nameof(Checkout));
        }
    }

    // GET: Order/CardSuccess  (Stripe sends the customer back here after paying)
    [HttpGet]
    [Authorize(Roles = "Member")]
    public async Task<IActionResult> CardSuccess(
        [FromQuery(Name = "session_id")] string? sessionId,
        CancellationToken cancellationToken)
    {
        var expected = HttpContext.Session.GetString("StripeSessionId");
        var orderType = HttpContext.Session.GetString("PendingOrderType") ?? "Takeout";

        // Must be the payment this customer started, and only usable once
        if (string.IsNullOrEmpty(expected) || expected != sessionId)
        {
            TempData["PaymentError"] = "Payment failed. Please try again.";
            return RedirectToAction(nameof(Checkout));
        }

        try
        {
            Stripe.StripeConfiguration.ApiKey = config["Stripe:SecretKey"];

            var session = await new SessionService()
                .GetAsync(sessionId, cancellationToken: cancellationToken);

            var cart = hp.GetCart();
            var products = await db.FoodItems
                .AsNoTracking()
                .Where(item => cart.Keys.Contains(item.Id!))
                .ToListAsync(cancellationToken);

            var expectedAmount = (long)Math.Round(
                products.Sum(p => p.Price * cart.GetValueOrDefault(p.Id!)) * 100);

            // Must be really paid, and for the amount currently in the cart
            if (session.PaymentStatus != "paid" || session.AmountTotal != expectedAmount)
            {
                TempData["PaymentError"] = "Payment failed. Please try again.";
                return RedirectToAction(nameof(Checkout));
            }
        }
        catch (Stripe.StripeException)
        {
            TempData["PaymentError"] = "Payment failed. Please try again.";
            return RedirectToAction(nameof(Checkout));
        }

        HttpContext.Session.Remove("StripeSessionId");
        HttpContext.Session.Remove("PendingOrderType");

        return await PlaceOrder("Card", orderType, cancellationToken);
    }

    // GET: Order/CardCancel  (customer pressed back / cancelled on the Stripe page)
    [HttpGet]
    [Authorize(Roles = "Member")]
    public IActionResult CardCancel()
    {
        HttpContext.Session.Remove("StripeSessionId");
        HttpContext.Session.Remove("PendingOrderType");

        TempData["PaymentError"] = "Payment failed or was cancelled. Please try again.";
        return RedirectToAction(nameof(Checkout));
    }


    // Creates the order + payment (used by Cash / E-Wallet, and by Card after Stripe succeeds)
    private async Task<IActionResult> PlaceOrder(
        string paymentMethod,
        string orderType,
        CancellationToken cancellationToken)
    {

        if (!int.TryParse(
                User.FindFirstValue(ClaimTypes.NameIdentifier),
                out var userId))
        {
            return Challenge();
        }

        var cart = hp.GetCart();

        if (cart.Count == 0)
            return RedirectToAction("ShoppingCart", "Cart");

        if (cart.Values.Any(quantity => quantity < 1 || quantity > MaxQuantity))
        {
            TempData["Error"] = "Each item quantity must be between 1 and 10.";
            return RedirectToAction("ShoppingCart", "Cart");
        }

        var modifiers = HttpContext.Session.Get<Dictionary<string, string>>("CartModifiers") ?? [];

        await using var transaction =
            await db.Database.BeginTransactionAsync(cancellationToken);

        var products = await db.FoodItems
            .Where(item => cart.Keys.Contains(item.Id!))
            .ToListAsync(cancellationToken);

        if (products.Count != cart.Count)
        {
            await transaction.RollbackAsync(cancellationToken);
            TempData["Error"] = "One or more food items in your cart are unavailable.";
            return RedirectToAction("ShoppingCart", "Cart");
        }

        var user = await db.Users.FirstOrDefaultAsync(
            account => account.UserId == userId &&
                       account.Role == "Member" &&
                       account.Status == "Active",
            cancellationToken);

        if (user is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Forbid();
        }

        // Deduct the ordered quantities without checking the current stock level.
        foreach (var (foodItemId, quantity) in cart)
        {
            await db.FoodItems
                .Where(item => item.Id == foodItemId)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        item => item.StockQty,
                        item => item.StockQty - quantity),
                    cancellationToken);
        }

        var order = new Order
        {
            UserId = user.UserId,
            User = user,
            QueueNumber = Random.Shared.Next(1, 1000),
            OrderType = orderType,
            OrderStatus = "Preparing",
            OrderDate = DateTime.UtcNow,
            TotalAmount = products.Sum(
                item => item.Price * cart[item.Id!]),
            Payment = null!
        };

        foreach (var (foodItemId, quantity) in cart)
        {
            var product = products.Single(item => item.Id == foodItemId);

            order.Items.Add(new OrderFoodItem
            {
                FoodItemId = product.Id,
                FoodItem = product,
                Quantity = quantity,
                UnitPrice = product.Price,
                Modifiers = modifiers.GetValueOrDefault(foodItemId)
            });
        }

        var payment = new Payment
        {
            Order = order,
            PaymentMethod = paymentMethod,
            PaymentStatus = paymentMethod == "Card" ? "Paid" : "Pending",
            PaymentDate = paymentMethod == "Card" ? DateTime.UtcNow : null
        };

        order.Payment = payment;
        db.Orders.Add(order);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        hp.SetCart();
        HttpContext.Session.Remove("CartModifiers");

        return RedirectToAction(
            nameof(OrderComplete),
            new { id = order.OrderId });
    }

    // GET: Order/OrderComplete
    [HttpGet]
    [Authorize(Roles = "Member")]
    public async Task<IActionResult> OrderComplete(
        int id,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Challenge();

        var order = await db.Orders
            .AsNoTracking()
            .Include(record => record.Items)
            .ThenInclude(item => item.FoodItem)
            .Include(record => record.Payment)
            .FirstOrDefaultAsync(
                record => record.OrderId == id &&
                          record.UserId == userId,
                cancellationToken);

        if (order is null)
            return NotFound();

        ViewBag.Id = order.OrderId;
        return View(order);
    }

    // GET: Order/Order
    // Members see only their own orders; admins see all orders.
    [HttpGet("Order")]
    public async Task<IActionResult> Order(
        string? status,
        string? payStatus,
        string? username,
        string? orderType,
        DateTime? afterDate,
        DateTime? beforeDate,
        decimal? minTotal,
        decimal? maxTotal,
        string? sort,
        string? dir,
        int page = 1,
        CancellationToken cancellationToken = default)
    {
        var isAdmin = User.IsInRole("Admin");

        status = string.IsNullOrWhiteSpace(status) ? null : status;
        payStatus = string.IsNullOrWhiteSpace(payStatus) ? null : payStatus;
        orderType = string.IsNullOrWhiteSpace(orderType) ? null : orderType;
        username = string.IsNullOrWhiteSpace(username) ? null : username.Trim();

        if (username is not null && username.Length > 50)
            username = username[..50];

        if (status is not null && !OrderStatuses.Contains(status))
            return BadRequest();

        if (payStatus is not null && !PaymentStatuses.Contains(payStatus))
            return BadRequest();

        if (orderType is not null && !OrderTypes.Contains(orderType))
            return BadRequest();

        // (1) Searching ------------------------
        var searched = db.Orders
            .AsNoTracking()
            .Include(order => order.User)
            .Include(order => order.Items)
            .Include(order => order.Payment)
            .AsQueryable();

        // Admins see every order, members only their own
        if (!isAdmin)
        {
            if (!TryGetUserId(out var userId))
                return Challenge();

            searched = searched.Where(order => order.UserId == userId);
        }

        if (status is not null)
            searched = searched.Where(order => order.OrderStatus == status);

        if (payStatus is not null)
            searched = searched.Where(order => order.Payment.PaymentStatus == payStatus);

        if (orderType is not null)
            searched = searched.Where(order => order.OrderType == orderType);

        // Customer search: admin only
        if (isAdmin && username is not null)
        {
            var name = username;
            searched = searched.Where(order =>
                order.User.Username != null && order.User.Username.Contains(name));
        }

        // Dates are picked in local time, but stored in UTC
        if (afterDate.HasValue)
        {
            var from = DateTime.SpecifyKind(afterDate.Value.Date, DateTimeKind.Local)
                .ToUniversalTime();
            searched = searched.Where(order => order.OrderDate >= from);
        }

        if (beforeDate.HasValue)
        {
            var to = DateTime.SpecifyKind(beforeDate.Value.Date.AddDays(1), DateTimeKind.Local)
                .ToUniversalTime();
            searched = searched.Where(order => order.OrderDate < to);
        }

        if (minTotal.HasValue && maxTotal.HasValue && minTotal > maxTotal)
            (minTotal, maxTotal) = (maxTotal, minTotal);

        if (minTotal.HasValue)
            searched = searched.Where(order => order.TotalAmount >= minTotal.Value);

        if (maxTotal.HasValue)
            searched = searched.Where(order => order.TotalAmount <= maxTotal.Value);

        // (2) Sorting --------------------------
        string[] sortKeys = ["Id", "Customer", "Date", "Queue", "Type", "Status", "Items", "Total", "Method", "PayStatus"];
        sort = sortKeys.Contains(sort) ? sort : "Date";
        dir = dir == "asc" ? "asc" : "des";
        var desc = dir == "des";

        IOrderedQueryable<Order> sorted = sort switch
        {
            "Id" => desc ? searched.OrderByDescending(o => o.OrderId)
                         : searched.OrderBy(o => o.OrderId),
            "Customer" => desc ? searched.OrderByDescending(o => o.User.Username)
                               : searched.OrderBy(o => o.User.Username),
            "Queue" => desc ? searched.OrderByDescending(o => o.QueueNumber)
: searched.OrderBy(o => o.QueueNumber),
            "Type" => desc ? searched.OrderByDescending(o => o.OrderType)
                           : searched.OrderBy(o => o.OrderType),
            "Status" => desc ? searched.OrderByDescending(o => o.OrderStatus)
                             : searched.OrderBy(o => o.OrderStatus),
            "Items" => desc ? searched.OrderByDescending(o => o.Items.Sum(i => i.Quantity))
                            : searched.OrderBy(o => o.Items.Sum(i => i.Quantity)),
            "Total" => desc ? searched.OrderByDescending(o => o.TotalAmount)
                            : searched.OrderBy(o => o.TotalAmount),
            "Method" => desc ? searched.OrderByDescending(o => o.Payment.PaymentMethod)
                             : searched.OrderBy(o => o.Payment.PaymentMethod),
            "PayStatus" => desc ? searched.OrderByDescending(o => o.Payment.PaymentStatus)
                                : searched.OrderBy(o => o.Payment.PaymentStatus),
            _ => desc ? searched.OrderByDescending(o => o.OrderDate)
                      : searched.OrderBy(o => o.OrderDate)
        };

        // (3) Paging ---------------------------
        const int pageSize = 10;

        var totalCount = await searched.CountAsync(cancellationToken);
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);

        var m = await sorted
            .ThenByDescending(o => o.OrderId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        ViewBag.Status = status;
        ViewBag.PayStatus = payStatus;
        ViewBag.Username = isAdmin ? username : null;
        ViewBag.OrderType = orderType;
        ViewBag.AfterDate = afterDate?.ToString("yyyy-MM-dd");
        ViewBag.BeforeDate = beforeDate?.ToString("yyyy-MM-dd");
        ViewBag.MinTotal = minTotal?.ToString(CultureInfo.InvariantCulture);
        ViewBag.MaxTotal = maxTotal?.ToString(CultureInfo.InvariantCulture);
        ViewBag.Sort = sort;
        ViewBag.Dir = dir;
        ViewBag.Page = page;
        ViewBag.TotalPages = totalPages;
        ViewBag.TotalCount = totalCount;

        if (Request.IsAjax())
            return PartialView("_OrderList", m);

        return View("Index", m);
    }

    // GET: Order/OrderDetail
    [HttpGet]
    public async Task<IActionResult> OrderDetail(
        int id,
        CancellationToken cancellationToken)
    {
        var m = db.Orders
            .AsNoTracking()
            .Include(order => order.User)
            .Include(order => order.Items)
            .ThenInclude(item => item.FoodItem)
            .ThenInclude(food => food!.Photos)
            .Include(order => order.Payment)
            .AsQueryable();

        if (!User.IsInRole("Admin"))
        {
            if (!TryGetUserId(out var userId))
                return Challenge();

            m = m.Where(order => order.UserId == userId);
        }

        var order = await m.FirstOrDefaultAsync(
            record => record.OrderId == id,
            cancellationToken);

        if (order is null)
            return RedirectToAction(nameof(Order));

        return View(order);
    }

    // POST: Order/SendReceipt
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Member")]
    public async Task<IActionResult> SendReceipt(
        int id,
        string? returnTo,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Challenge();

        var order = await db.Orders
            .AsNoTracking()
            .Include(o => o.User)
            .Include(o => o.Payment)
            .Include(o => o.Items)
            .ThenInclude(i => i.FoodItem)
            .FirstOrDefaultAsync(
                o => o.OrderId == id && o.UserId == userId,
                cancellationToken);

        if (order is null || string.IsNullOrWhiteSpace(order.User.Email))
            return NotFound();

        try
        {
            var pdf = ReceiptPdf.Create(order);

            using var mail = new MailMessage();
            mail.To.Add(order.User.Email);
            mail.Subject = $"E-Receipt for Order #{order.OrderId}";
            mail.Body = $"Dear {order.User.Username}, thank you for your order. Your e-receipt for order #{order.OrderId} is attached.";
            mail.Attachments.Add(new Attachment(
                new MemoryStream(pdf),
                $"E-Receipt-Order-{order.OrderId}.pdf",
                "application/pdf"));

            hp.SendEmail(mail);

            TempData["ReceiptMessage"] = $"E-receipt sent to {order.User.Email}.";
        }
        catch (Exception)
        {
            TempData["ReceiptMessage"] = "Could not send the e-receipt. Please try again later.";
        }

        return returnTo == "complete"
    ? RedirectToAction(nameof(OrderComplete), new { id })
    : RedirectToAction(nameof(OrderDetail), new { id });
    }

    // GET: Order/OrderPreparing  (admin: all orders being prepared, oldest first)
    [HttpGet]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> OrderPreparing(
        CancellationToken cancellationToken)
    {
        var m = await db.Orders
            .AsNoTracking()
            .Include(o => o.User)
            .Include(o => o.Items)
            .ThenInclude(i => i.FoodItem)
            .Where(o => o.OrderStatus == "Preparing")
            .OrderBy(o => o.OrderDate)
            .ToListAsync(cancellationToken);

        if (Request.IsAjax())
            return PartialView("_OrderPreparingList", m);

        return View(m);
    }
    // GET: Order/OrderDistribution
    // Items ordered per category. Admins: all orders; members: their own.
    [HttpGet]
    public async Task<IActionResult> OrderDistribution(
        CancellationToken cancellationToken)
    {
        var lines = db.OrderFoodItems.AsNoTracking().AsQueryable();

        if (!User.IsInRole("Admin"))
        {
            if (!TryGetUserId(out var userId))
                return Challenge();

            lines = lines.Where(line => line.Order!.UserId == userId);
        }

        var rows = await lines
            .GroupBy(line => line.FoodItem!.Category.Name)
            .Select(g => new { Name = g.Key, Count = g.Sum(line => line.Quantity) })
            .OrderByDescending(r => r.Count)
            .ToListAsync(cancellationToken);

        var m = rows.ToDictionary(r => r.Name ?? "Uncategorised", r => r.Count);

        return View(m);
    }
    // POST: Order/UpdateStatus
    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> UpdateStatus(
        OrderStatusUpdateVM vm,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid ||
            !OrderStatuses.Contains(vm.OrderStatus))
        {
            return BadRequest("Choose a valid order status.");
        }

        var order = await db.Orders.FirstOrDefaultAsync(
            record => record.OrderId == vm.OrderId,
            cancellationToken);

        if (order is null)
            return NotFound();
        // Locked once completed
        if (order.OrderStatus == "Completed")
            return BadRequest("Completed orders cannot be changed.");


        order.OrderStatus = vm.OrderStatus;
        await db.SaveChangesAsync(cancellationToken);

        if (Request.IsAjax()) return Ok();

        return RedirectToAction(
            nameof(OrderDetail),
            new { id = order.OrderId });
    }

    // POST: Order/UpdatePaymentStatus
    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> UpdatePaymentStatus(
        int orderId,
        string paymentStatus,
        CancellationToken cancellationToken)
    {
        if (!PaymentStatuses.Contains(paymentStatus))
            return BadRequest("Choose a valid payment status.");

        var payment = await db.Payments.FirstOrDefaultAsync(
            record => record.OrderId == orderId,
            cancellationToken);

        if (payment is null)
            return NotFound();



        payment.PaymentStatus = paymentStatus;
        payment.PaymentDate = paymentStatus == "Paid" ? DateTime.UtcNow : null;

        await db.SaveChangesAsync(cancellationToken);

        return Ok();
    }

    private bool TryGetUserId(out int userId) =>
        int.TryParse(
            User.FindFirstValue(ClaimTypes.NameIdentifier),
            out userId);
}
