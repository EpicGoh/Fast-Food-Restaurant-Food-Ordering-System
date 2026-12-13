"use strict";

const searchBox = document.getElementById("searchBox");
const categorySelect = document.getElementById("categorySelect");
const sortSelect = document.getElementById("sortSelect");
const pageSizeSelect = document.getElementById("pageSizeSelect");
const foodRows = document.getElementById("foodRows");
const previousPage = document.getElementById("previousPage");
const nextPage = document.getElementById("nextPage");
const pageInfo = document.getElementById("pageInfo");
const sortableHeaders = document.querySelectorAll(".sortable-th");
const deleteSelectedFoods = document.getElementById("deleteSelectedFoods");
const selectAllFoodItems = document.getElementById("selectAllFoodItems");
const selectedFoodCount = document.getElementById("selectedFoodCount");

let currentPage = 1;
let totalPages = 1;
let debounceTimer = null;
let currentSort = sortSelect?.value || "name";
const selectedFoodItems = new Set();
let isBulkDeleting = false;

function escapeHtml(value) {
    const element = document.createElement("div");
    element.textContent = value ?? "";
    return element.innerHTML;
}

function antiForgeryInput() {
    const token = document.querySelector(
        "#antiForgeryForm input[name='__RequestVerificationToken']"
    );

    if (!token) {
        return "";
    }

    return `<input type="hidden"
                   name="__RequestVerificationToken"
                   value="${escapeHtml(token.value)}">`;
}

function showFoodActionMessage(message, isError = false) {
    let status = document.getElementById("foodActionMessage");

    if (!status) {
        status = document.createElement("div");
        status.id = "foodActionMessage";
        status.setAttribute("role", "status");

        const table = foodRows?.closest("table");
        if (table) {
            table.insertAdjacentElement("beforebegin", status);
        }
    }

    if (!status) return;

    status.className = `alert ${isError ? "alert-danger" : "alert-success"}`;
    status.textContent = message;
}

function updateBulkDeleteControls() {
    if (deleteSelectedFoods) {
        deleteSelectedFoods.disabled =
            selectedFoodItems.size === 0 || isBulkDeleting;
    }

    if (selectedFoodCount) {
        selectedFoodCount.textContent =
            `${selectedFoodItems.size} selected`;
    }

    if (selectAllFoodItems) {
        const checkboxes = foodRows?.querySelectorAll(".food-item-select") ?? [];
        const checkedCount = [...checkboxes]
            .filter(checkbox => checkbox.checked)
            .length;

        selectAllFoodItems.checked =
            checkboxes.length > 0 && checkedCount === checkboxes.length;
        selectAllFoodItems.indeterminate =
            checkedCount > 0 && checkedCount < checkboxes.length;
        selectAllFoodItems.disabled = isBulkDeleting || checkboxes.length === 0;
    }

    foodRows?.querySelectorAll(".food-item-select").forEach(checkbox => {
        checkbox.disabled = isBulkDeleting;
    });
}

function updateSortIndicators() {
    const activeColumn = currentSort.replace(/_desc$/, "");
    const descending = currentSort.endsWith("_desc");

    sortableHeaders.forEach(header => {
        const isActive = header.dataset.sort === activeColumn;
        const label = header.dataset.label;

        header.textContent = isActive
            ? `${label} ${descending ? "↓" : "↑"}`
            : label;

        header.setAttribute(
            "aria-sort",
            isActive
                ? (descending ? "descending" : "ascending")
                : "none"
        );
    });
}

async function loadFoodItems() {
    if (!searchBox ||
        !categorySelect ||
        !sortSelect ||
        !pageSizeSelect ||
        !foodRows) {
        return false;
    }

    const parameters = new URLSearchParams({
        search: searchBox.value,
        categoryId: categorySelect.value,
        sort: currentSort,
        page: String(currentPage),
        pageSize: pageSizeSelect.value
    });

    const response = await fetch(
        `/FoodItem/Index?${parameters.toString()}`,
        {
            headers: {
                "X-Requested-With": "XMLHttpRequest"
            }
        }
    );

    if (!response.ok) {
        throw new Error("Could not load food items.");
    }

    const data = await response.json();
    totalPages = Math.max(Number(data.totalPages) || 1, 1);

    // If the deleted item was the last item on this page, go to the previous page.
    if (currentPage > totalPages) {
        currentPage = totalPages;
        return loadFoodItems();
    }

    selectedFoodItems.clear();
    foodRows.innerHTML = (data.items ?? []).map(item => {
        const photo = item.primaryPhoto
            ? `<img src="${escapeHtml(item.primaryPhoto)}"
                    alt="${escapeHtml(item.name)}"
                    style="width:60px;height:60px;object-fit:cover">`
            : "No photo";

        return `
            <tr>
                <td>
                    <input class="food-item-select"
                           type="checkbox"
                           value="${escapeHtml(item.id)}"
                           aria-label="Select ${escapeHtml(item.name)}">
                </td>
                <td>${photo}</td>
                <td>${escapeHtml(item.id)}</td>
                <td>${escapeHtml(item.name)}</td>
                <td>${escapeHtml(item.categoryName)}</td>
                <td>${Number(item.price).toFixed(2)}</td>
                <td>${Number(item.stockQty)}</td>
                <td>
                    <a class="btn btn-sm btn-outline-info"
                       href="/FoodItem/Details/${encodeURIComponent(item.id)}">
                        Details
                    </a>
                    <a class="btn btn-sm btn-outline-primary"
                       href="/FoodItem/Edit/${encodeURIComponent(item.id)}">
                        Edit
                    </a>
                    <form method="post"
                          action="/FoodItem/Delete/${encodeURIComponent(item.id)}"
                          class="d-inline"
                          data-food-delete
                          data-confirm="Delete this food item?">
                        ${antiForgeryInput()}
                        <button type="submit"
                                class="btn btn-sm btn-outline-danger">
                            Delete
                        </button>
                    </form>
                </td>
            </tr>
        `;
    }).join("");

    updateBulkDeleteControls();

    if (pageInfo) {
        pageInfo.textContent =
            `Page ${data.page} of ${totalPages} (${data.totalItems} items)`;
    }

    if (previousPage) {
        previousPage.disabled = Number(data.page) <= 1;
    }

    if (nextPage) {
        nextPage.disabled = Number(data.page) >= totalPages;
    }

    return true;
}

async function postFoodItemDelete(action, body) {
    const response = await fetch(action, {
        method: "POST",
        headers: {
            "X-Requested-With": "XMLHttpRequest"
        },
        body,
        credentials: "same-origin"
    });

    const result = await response.json();

    if (!response.ok || !result.success) {
        throw new Error(result.message || "Could not delete the food item.");
    }

    return result;
}

// The handler is on the table body, so it also catches forms added by later AJAX refreshes.
foodRows?.addEventListener("submit", async event => {
    const form = event.target.closest("form[data-food-delete]");
    if (!form) return;

    event.preventDefault();

    if (form.dataset.confirm && !window.confirm(form.dataset.confirm)) {
        return;
    }

    const button = form.querySelector("button[type='submit']");
    if (button) button.disabled = true;

    try {
        const result = await postFoodItemDelete(
            form.action,
            new FormData(form)
        );
        await loadFoodItems();
        showFoodActionMessage(result.message || "Food item deleted.");
    } catch (error) {
        showFoodActionMessage(
            error.message || "Could not delete the food item.",
            true
        );

        if (button) button.disabled = false;
    }
});

foodRows?.addEventListener("change", event => {
    const checkbox = event.target.closest(".food-item-select");
    if (!checkbox) return;

    if (checkbox.checked) {
        selectedFoodItems.add(checkbox.value);
    } else {
        selectedFoodItems.delete(checkbox.value);
    }

    updateBulkDeleteControls();
});

selectAllFoodItems?.addEventListener("change", () => {
    foodRows?.querySelectorAll(".food-item-select").forEach(checkbox => {
        checkbox.checked = selectAllFoodItems.checked;

        if (checkbox.checked) {
            selectedFoodItems.add(checkbox.value);
        } else {
            selectedFoodItems.delete(checkbox.value);
        }
    });

    updateBulkDeleteControls();
});

deleteSelectedFoods?.addEventListener("click", async () => {
    const itemIds = [...selectedFoodItems];
    if (itemIds.length === 0 || isBulkDeleting) return;

    const confirmMessage = itemIds.length === 1
        ? "Delete the selected food item?"
        : `Delete the ${itemIds.length} selected food items?`;

    if (!window.confirm(confirmMessage)) return;

    const token = document.querySelector(
        "#antiForgeryForm input[name='__RequestVerificationToken']"
    );

    if (!token) {
        showFoodActionMessage(
            "Could not delete the selected food items: security token is missing.",
            true
        );
        return;
    }

    isBulkDeleting = true;
    updateBulkDeleteControls();
    deleteSelectedFoods.textContent = "Deleting...";

    let deletedCount = 0;
    const failures = [];

    for (const id of itemIds) {
        const body = new FormData();
        body.append("__RequestVerificationToken", token.value);

        try {
            await postFoodItemDelete(
                `/FoodItem/Delete/${encodeURIComponent(id)}`,
                body
            );
            deletedCount++;
        } catch (error) {
            failures.push({
                id,
                message: error.message || "Could not delete the food item."
            });
        }
    }

    isBulkDeleting = false;
    deleteSelectedFoods.textContent = "Delete Selected";
    updateBulkDeleteControls();

    try {
        await loadFoodItems();
    } catch (error) {
        showFoodActionMessage(
            `Deleted ${deletedCount} item(s), but could not refresh the list: ${error.message}`,
            true
        );
        return;
    }

    const message = [
        `Deleted ${deletedCount} item(s).`,
        ...failures.map(failure => `${failure.id}: ${failure.message}`)
    ].join(" ");

    showFoodActionMessage(message, failures.length > 0);
});

function sortByHeader(header) {
    const column = header.dataset.sort;
    const activeColumn = currentSort.replace(/_desc$/, "");
    const currentlyDescending = currentSort.endsWith("_desc");

    // First click sorts ascending; clicking the same header again reverses it.
    if (activeColumn === column && !currentlyDescending) {
        currentSort = `${column}_desc`;
    } else {
        currentSort = column;
    }

    currentPage = 1;
    updateSortIndicators();
    loadFoodItems().catch(error => {
        showFoodActionMessage(error.message, true);
    });
}

if (searchBox) {
    searchBox.addEventListener("input", () => {
        clearTimeout(debounceTimer);

        debounceTimer = setTimeout(() => {
            currentPage = 1;
            loadFoodItems().catch(error => {
                showFoodActionMessage(error.message, true);
            });
        }, 300);
    });
}

if (sortSelect) {
    sortSelect.addEventListener("change", () => {
        currentSort = sortSelect.value;
        currentPage = 1;
        updateSortIndicators();

        loadFoodItems().catch(error => {
            showFoodActionMessage(error.message, true);
        });
    });
}

[categorySelect, pageSizeSelect].forEach(element => {
    if (element) {
        element.addEventListener("change", () => {
            currentPage = 1;

            loadFoodItems().catch(error => {
                showFoodActionMessage(error.message, true);
            });
        });
    }
});

if (previousPage) {
    previousPage.addEventListener("click", () => {
        if (currentPage > 1) {
            currentPage--;

            loadFoodItems().catch(error => {
                showFoodActionMessage(error.message, true);
            });
        }
    });
}

if (nextPage) {
    nextPage.addEventListener("click", () => {
        if (currentPage < totalPages) {
            currentPage++;

            loadFoodItems().catch(error => {
                showFoodActionMessage(error.message, true);
            });
        }
    });
}

sortableHeaders.forEach(header => {
    header.dataset.label = header.textContent.trim();
    header.style.cursor = "pointer";

    header.addEventListener("click", () => sortByHeader(header));

    header.addEventListener("keydown", event => {
        if (event.key === "Enter" || event.key === " ") {
            event.preventDefault();
            sortByHeader(header);
        }
    });
});

updateSortIndicators();

loadFoodItems().catch(error => {
    showFoodActionMessage(error.message, true);
});