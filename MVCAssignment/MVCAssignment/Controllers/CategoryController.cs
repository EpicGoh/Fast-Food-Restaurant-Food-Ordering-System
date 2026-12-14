using MVCAssignment.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using Microsoft.AspNetCore.Authorization;

namespace MVCAssignment.Controllers;

public class CategoryController(DB db) : Controller
{
    [HttpGet]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Index(
        string? search,
        string sort = "name",
        int page = 1,
        int pageSize = 10,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        // Show active and inactive categories so admins can reactivate them.
        var query = db.Categories.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(category => category.Name.Contains(term));
        }

        query = (sort ?? "name").ToLowerInvariant() switch
        {
            "id" => query.OrderBy(category => category.Id),
            "id_desc" => query.OrderByDescending(category => category.Id),
            "name_desc" => query.OrderByDescending(category => category.Name),
            "name" => query.OrderBy(category => category.Name),
            "description" => query.OrderBy(category => category.Description),
            "description_desc" => query.OrderByDescending(category => category.Description),
            "newest" => query.OrderByDescending(category => category.CreatedAt),
            _ => query.OrderBy(category => category.Name)
        };

        var total = await query.CountAsync(cancellationToken);
        var categories = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        if (IsAjaxRequest())
        {
            return Json(new
            {
                items = categories,
                page,
                pageSize,
                totalItems = total,
                totalPages = (int)Math.Ceiling((double)total / pageSize)
            });
        }

        return View(categories);
    }

    [HttpGet]
    [Authorize(Roles = "Admin")]
    public IActionResult Create() => View(new CategoryInsertVM());

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Create(
        CategoryInsertVM vm,
        CancellationToken cancellationToken)
    {
        var name = vm.Name?.Trim();

        if (!string.IsNullOrWhiteSpace(name))
        {
            var duplicateName = await db.Categories.AnyAsync(
                category => category.Name == name,
                cancellationToken);

            if (duplicateName)
            {
                ModelState.AddModelError(
                    nameof(vm.Name),
                    "This category name already exists.");
            }
        }

        if (!ModelState.IsValid)
            return IsAjaxRequest() ? ValidationProblem(ModelState) : View(vm);

        var newId = await GenerateCategoryIdAsync(cancellationToken);

        if (newId is null)
        {
            ModelState.AddModelError(
                string.Empty,
                "No more category IDs are available.");

            return IsAjaxRequest() ? ValidationProblem(ModelState) : View(vm);
        }

        db.Categories.Add(new Category
        {
            Id = newId,
            Name = name!,
            Description = vm.Description?.Trim(),
            IsActive = vm.IsActive,
            CreatedAt = DateTime.UtcNow
        });

        await db.SaveChangesAsync(cancellationToken);

        if (IsAjaxRequest())
        {
            TempData["Success"] = $"Category {name} created successfully.";
            return Json(new
            {
                success = true,
                redirectUrl = Url.Action(nameof(Index))
            });
        }

        return RedirectToAction(nameof(Index));
    }

    private async Task<string?> GenerateCategoryIdAsync(
        CancellationToken cancellationToken)
    {
        var ids = await db.Categories
            .AsNoTracking()
            .Select(category => category.Id)
            .ToListAsync(cancellationToken);

        var highestNumber = ids
            .Where(id => id is { Length: 4 } &&
                         id.StartsWith("C", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(id[1..], out _))
            .Select(id => int.Parse(id![1..]))
            .DefaultIfEmpty(0)
            .Max();

        var nextNumber = highestNumber + 1;
        return nextNumber > 999 ? null : $"C{nextNumber:000}";
    }

    [HttpGet]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Edit(
        string id,
        CancellationToken cancellationToken)
    {
        var category = await db.Categories
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (category is null)
            return NotFound();

        return View(new CategoryUpdateVM
        {
            OriginalId = category.Id,
            Id = category.Id,
            Name = category.Name,
            Description = category.Description,
            IsActive = category.IsActive
        });
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Edit(
        string id,
        CategoryUpdateVM vm,
        CancellationToken cancellationToken)
    {
        if (id != vm.OriginalId)
            return BadRequest();

        var oldCategory = await db.Categories
            .FirstOrDefaultAsync(c => c.Id == vm.OriginalId, cancellationToken);

        if (oldCategory is null)
            return NotFound();

        var idAlreadyUsed = await db.Categories.AnyAsync(
            c => c.Id == vm.Id && c.Id != vm.OriginalId,
            cancellationToken);

        if (idAlreadyUsed)
        {
            ModelState.AddModelError(
                nameof(vm.Id),
                "This category ID is already in use.");
        }

        var nameAlreadyUsed = await db.Categories.AnyAsync(
            c => c.Name == vm.Name && c.Id != vm.OriginalId,
            cancellationToken);

        if (nameAlreadyUsed)
        {
            ModelState.AddModelError(
                nameof(vm.Name),
                "This category name is already in use.");
        }

        if (!ModelState.IsValid)
            return IsAjaxRequest() ? ValidationProblem(ModelState) : View(vm);

        var newId = vm.Id.Trim();
        var changingId = !string.Equals(
            oldCategory.Id,
            newId,
            StringComparison.Ordinal);

        if (!changingId)
        {
            oldCategory.Name = vm.Name.Trim();
            oldCategory.Description = vm.Description?.Trim();
            oldCategory.IsActive = vm.IsActive;
            oldCategory.UpdatedAt = DateTime.UtcNow;

            await db.SaveChangesAsync(cancellationToken);

            if (IsAjaxRequest())
            {
                TempData["Success"] = $"Category {oldCategory.Name} updated successfully.";
                return Json(new
                {
                    success = true,
                    redirectUrl = Url.Action(nameof(Index))
                });
            }

            return RedirectToAction(nameof(Index));
        }

        await using var transaction =
            await db.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            oldCategory.Name = $"__moving_{Guid.NewGuid():N}";
            await db.SaveChangesAsync(cancellationToken);

            var replacement = new Category
            {
                Id = newId,
                Name = vm.Name.Trim(),
                Description = vm.Description?.Trim(),
                IsActive = vm.IsActive,
                CreatedAt = oldCategory.CreatedAt,
                UpdatedAt = DateTime.UtcNow
            };

            db.Categories.Add(replacement);
            await db.SaveChangesAsync(cancellationToken);

            // Preserve food-item relationships if the category ID is changed.
            var relatedFoodItems = await db.FoodItems
                .Where(item => item.CategoryId == vm.OriginalId)
                .ToListAsync(cancellationToken);

            foreach (var item in relatedFoodItems)
                item.CategoryId = newId;

            await db.SaveChangesAsync(cancellationToken);

            db.Categories.Remove(oldCategory);
            await db.SaveChangesAsync(cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            if (IsAjaxRequest())
            {
                TempData["Success"] = $"Category {replacement.Name} updated successfully.";
                return Json(new
                {
                    success = true,
                    redirectUrl = Url.Action(nameof(Index))
                });
            }

            return RedirectToAction(nameof(Index));
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    [HttpGet]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> CheckId(
        string id,
        string originalId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
            return Json(new { available = false });

        var available = !await db.Categories.AnyAsync(
            c => c.Id == id && c.Id != originalId,
            cancellationToken);

        return Json(new { available });
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(
        string id,
        CancellationToken cancellationToken)
    {
        var category = await db.Categories
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (category is null)
        {
            if (IsAjaxRequest())
            {
                return NotFound(new
                {
                    success = false,
                    message = "Category not found."
                });
            }

            return NotFound();
        }

        category.IsActive = false;
        category.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);

        var message =
            $"Category {category.Name} deactivated. It remains in the list and can be reactivated.";

        if (IsAjaxRequest())
            return Json(new { success = true, message });

        TempData["Success"] = message;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reactivate(
        string id,
        CancellationToken cancellationToken)
    {
        var category = await db.Categories
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (category is null)
        {
            if (IsAjaxRequest())
            {
                return NotFound(new
                {
                    success = false,
                    message = "Category not found."
                });
            }

            return NotFound();
        }

        category.IsActive = true;
        category.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);

        var message = $"Category {category.Name} reactivated.";

        if (IsAjaxRequest())
            return Json(new { success = true, message });

        TempData["Success"] = message;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeletePermanently(
        string id,
        CancellationToken cancellationToken)
    {
        var category = await db.Categories
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (category is null)
        {
            if (IsAjaxRequest())
            {
                return NotFound(new
                {
                    success = false,
                    message = "Category not found."
                });
            }

            return NotFound();
        }

        // The FoodItem -> Category FK uses Restrict.
        // Never delete or rewrite FoodItem rows.
        var hasFoodItems = await db.FoodItems
            .AnyAsync(item => item.CategoryId == id, cancellationToken);

        if (hasFoodItems)
        {
            var message =
                "This category cannot be permanently deleted because food items still use it. " +
                "Deactivate it instead, or move those items to another category first. " +
                "No food items were changed.";

            if (IsAjaxRequest())
            {
                return BadRequest(new
                {
                    success = false,
                    message
                });
            }

            TempData["Error"] = message;
            return RedirectToAction(nameof(Index));
        }

        db.Categories.Remove(category);
        await db.SaveChangesAsync(cancellationToken);

        var successMessage = $"Category {category.Name} permanently deleted.";

        if (IsAjaxRequest())
        {
            return Json(new
            {
                success = true,
                message = successMessage
            });
        }

        TempData["Success"] = successMessage;
        return RedirectToAction(nameof(Index));
    }

    private bool IsAjaxRequest() =>
        Request.Headers["X-Requested-With"] == "XMLHttpRequest";
}