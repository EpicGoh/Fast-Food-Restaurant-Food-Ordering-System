using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MVCAssignment.Models;

namespace MVCAssignment.Controllers;

public class CartController(DB db, Helper hp) : Controller
{
    // GET: Cart/Index (old links still work and land on /Cart)
    [HttpGet("Cart/Index")]
    [Authorize(Policy = "NotAdmin")]
    public IActionResult Index()
    {
        return RedirectToAction("ShoppingCart");
    }

    // GET: /Cart
    [HttpGet("Cart")]
    [Authorize(Policy = "NotAdmin")]
    public IActionResult ShoppingCart()
    {
        var cart = hp.GetCart();
        var modifiers = HttpContext.Session.Get<Dictionary<string, string>>("CartModifiers") ?? [];

        var m = db.FoodItems
            .AsNoTracking()
            .Include(f => f.Photos)
            .Where(f => cart.Keys.Contains(f.Id!))
            .ToList()
            .Select(f => new CartItem
            {
                FoodItem = f,
                Quantity = cart[f.Id!],
                Subtotal = f.Price * cart[f.Id!],
                Modifiers = modifiers.GetValueOrDefault(f.Id!),
                MaxAllowed = Math.Min(10, f.StockQty),
            })
            .ToList();

        ViewBag.GrandTotal = m.Sum(c => c.Subtotal);

        if (Request.IsAjax()) return PartialView("_ShoppingCart", m);

        return View("Index", m);
    }

    // GET: Cart/Quantities (menu page: how many of each item are in the cart)
    [HttpGet]
    public IActionResult Quantities()
    {
        return Json(hp.GetCart().Select(line => new { id = line.Key, quantity = line.Value }));
    }

    // POST: Cart/AddToCart
    // Menu page sends replace = true (set the exact quantity); details page adds to the cart
    [HttpPost]
    public IActionResult AddToCart(string foodItemId, int quantity, bool replace = false)
    {
        var f = db.FoodItems.Find(foodItemId);
        var limit = f == null ? 0 : Math.Min(10, f.StockQty);

        // Unknown item, sold out, or nothing chosen: add nothing
        if (f == null || limit < 1 || quantity < 1)
        {
            if (Request.IsAjax())
                return Json(new { success = false, message = "Could not add item" });

            TempData["CartMessage"] = "Could not add item";
            return RedirectToAction("Index", "Home");
        }

        var cart = hp.GetCart();

        // replace: the menu quantity becomes the cart quantity; otherwise add to what is there
        var wanted = replace ? quantity : cart.GetValueOrDefault(f.Id!) + quantity;
        var newQuantity = Math.Min(wanted, limit);

        cart[f.Id!] = newQuantity;   // one line per item
        hp.SetCart(cart);

        // Menu page (AJAX): answer with JSON, no redirect
        if (Request.IsAjax())
            return Json(new { success = true, message = "Item Added", quantity = newQuantity });

        // Details page (normal form post): go back to the menu, which shows the message
        TempData["CartMessage"] = "Item Added";
        return RedirectToAction("Index", "Home");
    }

    // POST: Cart/UpdateCart (quantity box inside the cart)
    [Authorize(Policy = "NotAdmin")]
    [HttpPost]
    public IActionResult UpdateCart(string foodItemId, int quantity)
    {
        var cart = hp.GetCart();

        // Only items already in the cart can be updated
        if (!cart.ContainsKey(foodItemId)) return RedirectToAction("ShoppingCart");

        var f = db.FoodItems.Find(foodItemId);
        var limit = f == null ? 0 : Math.Min(10, f.StockQty);

        if (quantity >= 1 && limit >= 1)
        {
            cart[foodItemId] = Math.Min(quantity, limit);
        }
        else
        {
            // Remove the item and its comment
            cart.Remove(foodItemId);

            var all = HttpContext.Session.Get<Dictionary<string, string>>("CartModifiers") ?? [];
            all.Remove(foodItemId);
            HttpContext.Session.Set("CartModifiers", all);
        }

        hp.SetCart(cart);

        return RedirectToAction("ShoppingCart");
    }

    // POST: Cart/UpdateModifiers (the notes box in the cart)
    [Authorize(Policy = "NotAdmin")]
    [HttpPost]
    public IActionResult UpdateModifiers(string foodItemId, string? modifiers)
    {
        // Only items that are in the cart can have a comment
        if (!hp.GetCart().ContainsKey(foodItemId)) return RedirectToAction("ShoppingCart");

        var all = HttpContext.Session.Get<Dictionary<string, string>>("CartModifiers") ?? [];
        var text = (modifiers ?? "").Trim();

        if (text.Length > 50) text = text[..50];

        if (text.Length == 0) all.Remove(foodItemId);
        else all[foodItemId] = text;

        HttpContext.Session.Set("CartModifiers", all);

        return RedirectToAction("ShoppingCart");
    }

    // POST: Cart/RemoveFromCart (remove the whole item)
    [Authorize(Policy = "NotAdmin")]
    [HttpPost]
    public IActionResult RemoveFromCart(string foodItemId)
    {
        var cart = hp.GetCart();
        cart.Remove(foodItemId);
        hp.SetCart(cart);

        var all = HttpContext.Session.Get<Dictionary<string, string>>("CartModifiers") ?? [];
        all.Remove(foodItemId);
        HttpContext.Session.Set("CartModifiers", all);

        return RedirectToAction("ShoppingCart");
    }

    // POST: Cart/ClearCart (empty everything)
    [Authorize(Policy = "NotAdmin")]
    [HttpPost]
    public IActionResult ClearCart()
    {
        hp.SetCart();
        HttpContext.Session.Remove("CartModifiers");

        return RedirectToAction("ShoppingCart");
    }
}