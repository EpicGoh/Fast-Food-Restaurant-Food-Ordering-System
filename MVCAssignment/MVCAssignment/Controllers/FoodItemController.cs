using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MVCAssignment.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;

namespace MVCAssignment.Controllers;

public class FoodItemController(DB db, IWebHostEnvironment environment) : Controller
{
    [HttpGet]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Index(
        string? search,
        string? categoryId,
        string sort = "name",
        int page = 1,
        int pageSize = 10,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = db.FoodItems
            .AsNoTracking()
            .Include(item => item.Category)
            .Include(item => item.Photos)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();

            query = query.Where(item =>
                item.Name.Contains(term) ||
                (item.Description != null && item.Description.Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(categoryId))
        {
            query = query.Where(item => item.CategoryId == categoryId);
        }

        query = (sort ?? "name").ToLowerInvariant() switch
        {
            "id" => query.OrderBy(item => item.Id),
            "id_desc" => query.OrderByDescending(item => item.Id),
            "name" => query.OrderBy(item => item.Name),
            "name_desc" => query.OrderByDescending(item => item.Name),
            "category" => query.OrderBy(item => item.Category.Name),
            "category_desc" => query.OrderByDescending(item => item.Category.Name),
            "price" => query.OrderBy(item => item.Price),
            "price_desc" => query.OrderByDescending(item => item.Price),
            "stock" => query.OrderBy(item => item.StockQty),
            "stock_desc" => query.OrderByDescending(item => item.StockQty),
            "newest" => query.OrderByDescending(item => item.CreatedAt),
            _ => query.OrderBy(item => item.Name)
        };

        var totalItems = await query.CountAsync(cancellationToken);

        var items = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        if (IsAjaxRequest())
        {
            return Json(new
            {
                items = items.Select(item => new
                {
                    item.Id,
                    item.Name,
                    item.Description,
                    item.CategoryId,
                    CategoryName = item.Category.Name,
                    item.Price,
                    item.StockQty,
                    PrimaryPhoto = item.Photos
                        .OrderByDescending(photo => photo.IsPrimary)
                        .ThenBy(photo => photo.DisplayOrder)
                        .Select(photo => photo.ImagePath)
                        .FirstOrDefault()
                }),
                page,
                pageSize,
                totalItems,
                totalPages = (int)Math.Ceiling(
                    (double)totalItems / pageSize)
            });
        }

        ViewBag.Categories = await db.Categories
            .AsNoTracking()
            .Where(category => category.IsActive)
            .OrderBy(category => category.Name)
            .ToListAsync(cancellationToken);

        return View(items);
    }

    [HttpGet]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Create(
        CancellationToken cancellationToken)
    {
        var vm = new FoodItemInsertVM
        {
            Id = await GetNextFoodItemIdAsync(cancellationToken) ?? string.Empty
        };

        if (string.IsNullOrEmpty(vm.Id))
        {
            TempData["Error"] =
                "No food-item IDs are available. The F001–F999 range is full.";

            return RedirectToAction(nameof(Index));
        }

        await PopulateCategories(vm.Categories, cancellationToken);
        return View(vm);
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Create(
        FoodItemInsertVM vm,
        CancellationToken cancellationToken)
    {
        // Generate the ID on the server rather than trusting a browser-submitted ID.
        vm.Id = await GetNextFoodItemIdAsync(cancellationToken) ?? string.Empty;
        ModelState.Remove(nameof(vm.Id));

        if (string.IsNullOrEmpty(vm.Id))
        {
            ModelState.AddModelError(
                nameof(vm.Id),
                "No food-item IDs are available. The F001–F999 range is full.");
        }

        var category = await db.Categories.FirstOrDefaultAsync(
            category =>
                category.Id == vm.CategoryId &&
                category.IsActive,
            cancellationToken);

        if (category is null)
        {
            ModelState.AddModelError(
                nameof(vm.CategoryId),
                "Select an active category.");
        }

        if (!ModelState.IsValid)
        {
            await PopulateCategories(vm.Categories, cancellationToken);
            return IsAjaxRequest() ? ValidationProblem(ModelState) : View(vm);
        }

        var item = new FoodItem
        {
            Id = vm.Id,
            CategoryId = vm.CategoryId,
            Category = category!,
            Name = vm.Name.Trim(),
            Description = vm.Description?.Trim(),
            Price = vm.Price,
            StockQty = vm.StockQty,
            CreatedAt = DateTime.UtcNow
        };

        try
        {
            await AddPhotos(item, vm.Photos, cancellationToken);

            db.FoodItems.Add(item);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (InvalidDataException ex)
        {
            // Remove image files saved before a later photo failed.
            foreach (var photo in item.Photos)
            {
                try
                {
                    var diskPath = GetFoodPhotoDiskPath(photo.ImagePath);

                    if (System.IO.File.Exists(diskPath))
                    {
                        System.IO.File.Delete(diskPath);
                    }
                }
                catch (InvalidDataException)
                {
                    // Ignore invalid paths while cleaning up uploaded files.
                }
            }

            ModelState.AddModelError(nameof(vm.Photos), ex.Message);
            await PopulateCategories(vm.Categories, cancellationToken);
            return IsAjaxRequest() ? ValidationProblem(ModelState) : View(vm);
        }

        TempData["Success"] = $"Food item {item.Id} created successfully.";
        if (IsAjaxRequest())
        {
            return Json(new
            {
                success = true,
                redirectUrl = Url.Action(nameof(Index))
            });
        }
        return RedirectToAction(nameof(Index));
    }

    private async Task<string?> GetNextFoodItemIdAsync(
        CancellationToken cancellationToken)
    {
        var existingIds = await db.FoodItems
            .AsNoTracking()
            .Select(item => item.Id)
            .ToListAsync(cancellationToken);

        var usedIds = existingIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var number = 1; number <= 999; number++)
        {
            var candidate = $"F{number:000}";

            if (!usedIds.Contains(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    [HttpGet]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Edit(
        string id,
        CancellationToken cancellationToken)
    {
        var item = await db.FoodItems
            .Include(foodItem => foodItem.Photos)
            .FirstOrDefaultAsync(
                foodItem => foodItem.Id == id,
                cancellationToken);

        if (item is null)
        {
            return NotFound();
        }

        var vm = new FoodItemUpdateVM
        {
            Id = item.Id,
            CategoryId = item.CategoryId,
            Name = item.Name,
            Description = item.Description,
            Price = item.Price,
            StockQty = item.StockQty,

            ExistingPhotos = item.Photos
                .OrderBy(photo => photo.DisplayOrder)
                .Select(photo => new FoodItemPhotoEditVM
                {
                    PhotoId = photo.PhotoId,
                    ImagePath = photo.ImagePath
                })
                .ToList()
        };

        await PopulateCategories(
            vm.Categories,
            cancellationToken,
            item.CategoryId);

        return View(vm);
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Edit(
        string id,
        FoodItemUpdateVM vm,
        CancellationToken cancellationToken)
    {
        if (id != vm.Id)
        {
            return BadRequest();
        }

        var item = await db.FoodItems
            .Include(foodItem => foodItem.Photos)
            .FirstOrDefaultAsync(
                foodItem => foodItem.Id == id,
                cancellationToken);

        if (item is null)
        {
            return NotFound();
        }

        var categoryExists = await db.Categories.AnyAsync(
            category =>
                category.Id == vm.CategoryId &&
                category.IsActive,
            cancellationToken);

        if (!categoryExists)
        {
            ModelState.AddModelError(
                nameof(vm.CategoryId),
                "Select an active category.");
        }

        if (!ModelState.IsValid)
        {
            await PopulateCategories(
                vm.Categories,
                cancellationToken,
                item.CategoryId);

            vm.ExistingPhotos = item.Photos
                .OrderBy(photo => photo.DisplayOrder)
                .Select(photo => new FoodItemPhotoEditVM
                {
                    PhotoId = photo.PhotoId,
                    ImagePath = photo.ImagePath
                })
                .ToList();

            return IsAjaxRequest() ? ValidationProblem(ModelState) : View(vm);
        }

        item.CategoryId = vm.CategoryId;
        item.Name = vm.Name.Trim();
        item.Description = vm.Description?.Trim();
        item.Price = vm.Price;
        item.StockQty = vm.StockQty;
        item.UpdatedAt = DateTime.UtcNow;

        try
        {
            await AddPhotos(
                item,
                vm.Photos ?? new List<IFormFile>(),
                cancellationToken);

            await db.SaveChangesAsync(cancellationToken);
        }
        catch (InvalidDataException ex)
        {
            ModelState.AddModelError(nameof(vm.Photos), ex.Message);

            await PopulateCategories(
                vm.Categories,
                cancellationToken,
                item.CategoryId);

            vm.ExistingPhotos = item.Photos
                .Where(photo => photo.PhotoId != 0)
                .OrderBy(photo => photo.DisplayOrder)
                .Select(photo => new FoodItemPhotoEditVM
                {
                    PhotoId = photo.PhotoId,
                    ImagePath = photo.ImagePath
                })
                .ToList();

            return IsAjaxRequest() ? ValidationProblem(ModelState) : View(vm);
        }

        TempData["Success"] = "Food item updated successfully.";
        if (IsAjaxRequest())
        {
            return Json(new
            {
                success = true,
                redirectUrl = Url.Action(nameof(Index))
            });
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Details(
        string id,
        CancellationToken cancellationToken)
    {
        var item = await db.FoodItems
            .AsNoTracking()
            .Include(foodItem => foodItem.Category)
            .Include(foodItem => foodItem.Photos)
            .FirstOrDefaultAsync(
                foodItem => foodItem.Id == id,
                cancellationToken);

        if (item is null)
        {
            return NotFound();
        }

        return View(item);
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(
        string id,
        CancellationToken cancellationToken)
    {
        var item = await db.FoodItems
            .Include(foodItem => foodItem.Photos)
            .FirstOrDefaultAsync(
                foodItem => foodItem.Id == id,
                cancellationToken);

        if (item is null)
        {
            if (IsAjaxRequest())
            {
                return NotFound(new
                {
                    success = false,
                    message = "Food item not found."
                });
            }

            return NotFound();
        }

        var isInAnOrder = await db.OrderFoodItems
            .AnyAsync(
                orderItem => orderItem.FoodItemId == id,
                cancellationToken);

        if (isInAnOrder)
        {
            const string errorMessage =
                "This food item is referenced by an order and cannot be deleted.";

            if (IsAjaxRequest())
            {
                return BadRequest(new
                {
                    success = false,
                    message = errorMessage
                });
            }

            TempData["Error"] = errorMessage;
            return RedirectToAction(nameof(Index));
        }

        var imagePaths = item.Photos
            .Select(photo => photo.ImagePath)
            .ToList();

        db.FoodItems.Remove(item);
        await db.SaveChangesAsync(cancellationToken);

        foreach (var imagePath in imagePaths)
        {
            try
            {
                var diskPath = GetFoodPhotoDiskPath(imagePath);

                if (System.IO.File.Exists(diskPath))
                {
                    System.IO.File.Delete(diskPath);
                }
            }
            catch (InvalidDataException)
            {
                // Do not let an invalid stored path prevent the database deletion.
            }
        }

        const string successMessage = "Food item deleted.";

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

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> ReorderPhotos(
        string id,
        [FromBody] PhotoOrderRequest request,
        CancellationToken cancellationToken)
    {
        var photos = await db.FoodItemPhotos
            .Where(photo => photo.FoodItemId == id)
            .ToListAsync(cancellationToken);

        if (request is null ||
            request.PhotoIds is null ||
            request.PhotoIds.Count != photos.Count ||
            request.PhotoIds.Distinct().Count() != request.PhotoIds.Count ||
            !request.PhotoIds.All(photoId =>
                photos.Any(photo => photo.PhotoId == photoId)))
        {
            return BadRequest(new
            {
                error = "Invalid photo order."
            });
        }

        for (var index = 0; index < request.PhotoIds.Count; index++)
        {
            var photo = photos.Single(
                photo => photo.PhotoId == request.PhotoIds[index]);

            photo.DisplayOrder = index;
            photo.IsPrimary = index == 0;
        }

        await db.SaveChangesAsync(cancellationToken);

        return Ok(new
        {
            success = true
        });
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> RotatePhoto(
        string id,
        int photoId,
        CancellationToken cancellationToken)
    {
        var photo = await db.FoodItemPhotos
            .FirstOrDefaultAsync(
                itemPhoto =>
                    itemPhoto.PhotoId == photoId &&
                    itemPhoto.FoodItemId == id,
                cancellationToken);

        if (photo is null)
        {
            return NotFound();
        }

        try
        {
            await RotatePhotoAsync(photo.ImagePath, cancellationToken);

            return Ok(new
            {
                success = true,
                imagePath = photo.ImagePath
            });
        }
        catch (InvalidDataException)
        {
            return BadRequest(new
            {
                error = "Invalid image path."
            });
        }
        catch (Exception)
        {
            return StatusCode(
                500,
                new
                {
                    error = "Could not rotate the image."
                });
        }
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> DeletePhoto(
        string id,
        int photoId,
        CancellationToken cancellationToken)
    {
        var photo = await db.FoodItemPhotos
            .FirstOrDefaultAsync(
                itemPhoto =>
                    itemPhoto.PhotoId == photoId &&
                    itemPhoto.FoodItemId == id,
                cancellationToken);

        if (photo is null)
        {
            return NotFound();
        }

        var diskPath = GetFoodPhotoDiskPath(photo.ImagePath);

        db.FoodItemPhotos.Remove(photo);
        await db.SaveChangesAsync(cancellationToken);

        if (System.IO.File.Exists(diskPath))
        {
            System.IO.File.Delete(diskPath);
        }

        var remainingPhotos = await db.FoodItemPhotos
            .Where(itemPhoto => itemPhoto.FoodItemId == id)
            .OrderBy(itemPhoto => itemPhoto.DisplayOrder)
            .ToListAsync(cancellationToken);

        for (var index = 0; index < remainingPhotos.Count; index++)
        {
            remainingPhotos[index].DisplayOrder = index;
            remainingPhotos[index].IsPrimary = index == 0;
        }

        await db.SaveChangesAsync(cancellationToken);

        return Ok(new
        {
            success = true
        });
    }

    [HttpGet]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> CheckId(
        string id,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return Json(true);
        }

        var exists = await db.FoodItems.AnyAsync(
            item => item.Id == id,
            cancellationToken);

        return Json(!exists);
    }

    private async Task AddPhotos(
        FoodItem item,
        IEnumerable<IFormFile> files,
        CancellationToken cancellationToken)
    {
        if (files is null)
        {
            return;
        }

        var photosToAdd = files
            .Where(file => file is not null && file.Length > 0)
            .ToList();

        var existingPhotoCount = await db.FoodItemPhotos
            .CountAsync(
                photo => photo.FoodItemId == item.Id,
                cancellationToken);

        foreach (var file in photosToAdd)
        {
            var imagePath = await SavePhotoAsync(
                file,
                cancellationToken);

            item.Photos ??= new List<FoodItemPhoto>();

            item.Photos.Add(new FoodItemPhoto
            {
                FoodItemId = item.Id,
                FoodItem = item,
                ImagePath = imagePath,
                DisplayOrder = existingPhotoCount,
                IsPrimary = existingPhotoCount == 0,
                UploadedAt = DateTime.UtcNow
            });

            existingPhotoCount++;
        }
    }

    private async Task<string> SavePhotoAsync(
        IFormFile file,
        CancellationToken cancellationToken)
    {
        const long maxFileSize = 5 * 1024 * 1024;

        var allowedExtensions = new[]
        {
            ".jpg",
            ".jpeg",
            ".png",
            ".webp"
        };

        var extension = Path.GetExtension(file.FileName);

        if (file.Length <= 0 || file.Length > maxFileSize)
        {
            throw new InvalidDataException(
                "Each image must be no larger than 5 MB.");
        }

        if (!allowedExtensions.Contains(
                extension,
                StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "Only JPG, JPEG, PNG, and WEBP images are allowed.");
        }

        await using var input = file.OpenReadStream();

        using var image = await Image.LoadAsync(
            input,
            cancellationToken);

        image.Mutate(operation => operation.AutoOrient());

        var folder = Path.Combine(
            environment.WebRootPath,
            "images",
            "food");

        Directory.CreateDirectory(folder);

        var fileName = $"{Guid.NewGuid():N}.jpg";
        var diskPath = Path.Combine(folder, fileName);

        await image.SaveAsJpegAsync(
            diskPath,
            new JpegEncoder
            {
                Quality = 85
            },
            cancellationToken);

        return $"/images/food/{fileName}";
    }

    private async Task RotatePhotoAsync(
        string imagePath,
        CancellationToken cancellationToken)
    {
        var diskPath = GetFoodPhotoDiskPath(imagePath);

        await using var input = System.IO.File.OpenRead(diskPath);

        using var image = await Image.LoadAsync(
            input,
            cancellationToken);

        image.Mutate(operation => operation.Rotate(RotateMode.Rotate90));

        await image.SaveAsJpegAsync(
            diskPath,
            new JpegEncoder
            {
                Quality = 85
            },
            cancellationToken);
    }

    private string GetFoodPhotoDiskPath(string imagePath)
    {
        var fileName = Path.GetFileName(imagePath);

        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new InvalidDataException("Invalid image path.");
        }

        var folder = Path.Combine(
            environment.WebRootPath,
            "images",
            "food");

        var fullFolder =
            Path.GetFullPath(folder) +
            Path.DirectorySeparatorChar;

        var fullPath = Path.GetFullPath(
            Path.Combine(folder, fileName));

        if (!fullPath.StartsWith(
                fullFolder,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Invalid image path.");
        }

        return fullPath;
    }

    private async Task PopulateCategories(
        List<CategoryOptionVM> categories,
        CancellationToken cancellationToken,
        string? includeCategoryId = null)
    {
        categories.Clear();

        categories.AddRange(
            await db.Categories
                .AsNoTracking()
                .Where(category =>
                    category.IsActive ||
                    (includeCategoryId != null &&
                     category.Id == includeCategoryId))
                .OrderBy(category => category.Name)
                .Select(category => new CategoryOptionVM
                {
                    Id = category.Id!,
                    Name = category.Name!
                })
                .ToListAsync(cancellationToken));
    }

    private bool IsAjaxRequest()
    {
        return Request.Headers["X-Requested-With"] == "XMLHttpRequest";
    }
}

public sealed class PhotoOrderRequest
{
    public List<int> PhotoIds { get; set; } = new();
}