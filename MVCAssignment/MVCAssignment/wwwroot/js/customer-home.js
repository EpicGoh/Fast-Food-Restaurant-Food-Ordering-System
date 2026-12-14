const searchBox = document.getElementById("searchBox");
const categorySelect = document.getElementById("categorySelect");
const sortSelect = document.getElementById("sortSelect");
const pageSizeSelect = document.getElementById("pageSizeSelect");
const foodGrid = document.getElementById("foodGrid");
const previousPage = document.getElementById("previousPage");
const nextPage = document.getElementById("nextPage");
const pageInfo = document.getElementById("pageInfo");

let currentPage = 1;
let totalPages = 1;
let searchTimer;
const cartToast = document.getElementById("cartToast");
let toastTimer;
let cartQuantities = {};

function showToast(message) {
    if (!cartToast) {
        return;
    }

    cartToast.textContent = message;
    cartToast.classList.add("show");

    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => cartToast.classList.remove("show"), 2000);
}

// Message left by a redirect (for example from the details page)
if (cartToast && cartToast.dataset.message) {
    showToast(cartToast.dataset.message);
}

function escapeHtml(value) {
    const element = document.createElement("div");
    element.textContent = value ?? "";
    return element.innerHTML;
}

function formatPrice(value) {
    return new Intl.NumberFormat(undefined, {
        style: "currency",
        currency: "USD"
    }).format(Number(value) || 0);
}

function clampQuantity(input) {
    const stock = Math.max(0, Number(input.dataset.stock) || 0);

    if (stock <= 0) {
        input.value = "0";
        return;
    }

    const quantity = Number(input.value) || 1;
    input.value = String(Math.max(1, Math.min(stock, quantity)));
}

async function loadFoods() {
    if (!searchBox || !categorySelect || !sortSelect ||
        !pageSizeSelect || !foodGrid) {
        return;
    }

    const parameters = new URLSearchParams({
        search: searchBox.value,
        categoryId: categorySelect.value,
        sort: sortSelect.value,
        page: String(currentPage),
        pageSize: pageSizeSelect.value
    });

    try {
        const response = await fetch(`/Home/Index?${parameters.toString()}`, {
            headers: {
                "X-Requested-With": "XMLHttpRequest"
            }
        });

        if (!response.ok) {
            foodGrid.innerHTML =
                '<p class="text-danger">Unable to load menu.</p>';
            return;
        }

        const data = await response.json();
        // How many of each item are already in the cart
        try {
            const cartResponse = await fetch("/Cart/Quantities", { cache: "no-store" });

            if (cartResponse.ok) {
                cartQuantities = Object.fromEntries(
                    (await cartResponse.json()).map(line => [line.id, line.quantity])
                );
            }
        } catch (error) {
            console.error("Unable to load cart quantities:", error);
        }
        totalPages = Math.max(Number(data.totalPages) || 1, 1);

        if (categorySelect.options.length === 1 && data.categories) {
            data.categories.forEach(category => {
                categorySelect.add(
                    new Option(category.name, category.id)
                );
            });
        }

        foodGrid.innerHTML = (data.items ?? []).map(item => {
            const stock = Math.max(0, Number(item.stockQty) || 0);
            const soldOut = stock === 0;
            const maxQuantity = Math.min(10, stock);
            const startQuantity = soldOut
                ? 0
                : Math.max(1, Math.min(Number(cartQuantities[item.id]) || 1, maxQuantity));
            const foodId = escapeHtml(item.id);
            const foodName = escapeHtml(item.name);

            const photo = item.primaryPhoto
                ? `<img src="${escapeHtml(item.primaryPhoto)}"
                        class="card-img-top"
                        alt="${foodName}"
                        style="height:220px;object-fit:cover">`
                : `<div class="card-img-top bg-secondary-subtle
                             d-flex align-items-center justify-content-center"
                        style="height:220px">
                        No photo
                   </div>`;

            return `
                <div class="col-sm-6 col-lg-4">
                    <div class="card h-100">
                        ${photo}

                        <div class="card-body">
                            <h5 class="card-title">${foodName}</h5>
                            <p class="text-muted mb-1">
                                ${escapeHtml(item.categoryName)}
                            </p>
                            <p class="fw-bold mb-2">
                            RM ${item.price.toFixed(2)}
                            </p>

                            ${soldOut
                    ? `<span class="badge text-bg-danger">
                                       Sold out
                                   </span>`
                    : `<span class="badge text-bg-success">
                                       ${stock} in stock
                                   </span>`}

                            <div class="d-flex flex-wrap align-items-center
                                        gap-2 mt-3">
                                <div class="input-group quantity-stepper"
                                     style="width:130px">
                                    <button type="button"
                                            class="btn btn-outline-secondary
                                                   quantity-step"
                                            data-step="-1"
                                            aria-label="Decrease quantity"
                                            ${soldOut ? "disabled" : ""}>
                                        −
                                    </button>

                                    <input type="number"
                                           class="form-control text-center
                                                  food-quantity"
                                           value="${startQuantity}"
                                           min="${soldOut ? 0 : 1}"
                                           max="${maxQuantity}"
                                           data-stock="${maxQuantity}"
                                           data-food-id="${foodId}"
                                           aria-label="Quantity for ${foodName}"
                                           ${soldOut ? "disabled" : ""} />

                                    <button type="button"
                                            class="btn btn-outline-secondary
                                                   quantity-step"
                                            data-step="1"
                                            aria-label="Increase quantity"
                                            ${soldOut ? "disabled" : ""}>
                                        +
                                    </button>
                                </div>

                                <button type="button"
                                        class="btn btn-primary add-to-cart"
                                        data-food-id="${foodId}"
                                        ${soldOut ? "disabled" : ""}>
                                    Add to Cart
                                </button>

                                <a class="btn btn-outline-primary"
                                   href="/Home/Details/${encodeURIComponent(item.id)}">
                                    Details
                                </a>

                                
                            </div>
                        </div>
                    </div>
                </div>`;
        }).join("") || `
            <div class="col-12">
                <p class="text-muted">No food items found.</p>
            </div>`;

        if (pageInfo) {
            pageInfo.textContent =
                `Page ${data.page} of ${totalPages}`;
        }

        if (previousPage) {
            previousPage.disabled = Number(data.page) <= 1;
        }

        if (nextPage) {
            nextPage.disabled = Number(data.page) >= totalPages;
        }
    } catch (error) {
        console.error("Unable to load menu:", error);
        foodGrid.innerHTML =
            '<p class="text-danger">Unable to load menu.</p>';
    }
}

// Handle the minus and plus buttons for food cards.
if (foodGrid) {
    // Plus and minus buttons
    foodGrid.addEventListener("click", event => {
        const button = event.target.closest(".quantity-step");

        if (!button || button.disabled) {
            return;
        }

        const stepper = button.closest(".quantity-stepper");
        const input = stepper?.querySelector(".food-quantity");

        if (!input || input.disabled) {
            return;
        }

        const step = Number(button.dataset.step) || 0;

        // data-stock holds the limit: 10 or the stock, whichever is less
        const maxQuantity = Math.min(10, Math.max(0, Number(input.dataset.stock) || 0));
        const current = Number(input.value) || 1;

        input.value = String(Math.max(1, Math.min(maxQuantity, current + step)));
    });

    // Clamp manually entered values when the customer leaves the input.
    foodGrid.addEventListener("change", event => {
        const input = event.target.closest(".food-quantity");

        if (input && !input.disabled) {
            clampQuantity(input);
        }
    });

    // Add to Cart: post in the background and show "Item Added", no page refresh
    foodGrid.addEventListener("click", async event => {
        const button = event.target.closest(".add-to-cart");

        if (!button || button.disabled) {
            return;
        }

        const input = button.closest(".d-flex")?.querySelector(".food-quantity");

        if (!input) {
            return;
        }

        button.disabled = true;

        try {
            const response = await fetch("/Cart/AddToCart", {
                method: "POST",
                headers: {
                    "X-Requested-With": "XMLHttpRequest",
                    "Content-Type": "application/x-www-form-urlencoded"
                },
                body: new URLSearchParams({
                    foodItemId: button.dataset.foodId,
                    quantity: input.value,
                    replace: "true"
                })
            });

            const data = await response.json();

            if (data.success) {
                // Keep the box showing what is really in the cart
                input.value = String(data.quantity);
                cartQuantities[button.dataset.foodId] = data.quantity;
            }

            showToast(data.message || "Item Added");
        } catch (error) {
            console.error(error);
            showToast("Could not add item");
        } finally {
            button.disabled = false;
        }
    });
}

if (searchBox) {
    searchBox.addEventListener("input", () => {
        clearTimeout(searchTimer);

        searchTimer = setTimeout(() => {
            currentPage = 1;
            loadFoods();
        }, 300);
    });
}

if (categorySelect) {
    categorySelect.addEventListener("change", () => {
        currentPage = 1;
        loadFoods();
    });
}

if (sortSelect) {
    sortSelect.addEventListener("change", () => {
        currentPage = 1;
        loadFoods();
    });
}

if (pageSizeSelect) {
    pageSizeSelect.addEventListener("change", () => {
        currentPage = 1;
        loadFoods();
    });
}

if (previousPage) {
    previousPage.addEventListener("click", () => {
        if (currentPage > 1) {
            currentPage--;
            loadFoods();
        }
    });
}

if (nextPage) {
    nextPage.addEventListener("click", () => {
        if (currentPage < totalPages) {
            currentPage++;
            loadFoods();
        }
    });
}

loadFoods();
