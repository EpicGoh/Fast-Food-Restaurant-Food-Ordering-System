"use strict";
document.querySelectorAll("form[data-food-item-ajax-form]").forEach(form => {
    form.addEventListener("submit", async event => {
        if (window.jQuery && !window.jQuery(form).valid()) {
            return;
        }
        event.preventDefault();
        const submitButton = form.querySelector("button[type='submit']");
        if (submitButton) {
            submitButton.disabled = true;
        }
        clearServerErrors(form);
        let isRedirecting = false;
        try {
            const response = await fetch(form.action, {
                method: (form.method || "POST").toUpperCase(),
                body: new FormData(form),
                credentials: "same-origin",
                headers: {
                    "X-Requested-With": "XMLHttpRequest"
                }
            });
            const result = await response.json();
            if (!response.ok) {
                if (result.errors) {
                    showServerErrors(form, result.errors);
                } else {
                    showFormMessage(
                        form,
                        result.message || "The food item could not be saved."
                    );
                }
                return;
            }
            if (result.success && result.redirectUrl) {
                isRedirecting = true;
                window.location.assign(result.redirectUrl);
                return;
            }
            throw new Error("The food item could not be saved.");
        } catch (error) {
            showFormMessage(
                form,
                error.message ||
                "A network error occurred while saving the food item."
            );
        } finally {
            if (submitButton && !isRedirecting) {
                submitButton.disabled = false;
            }
        }
    });
});
function clearServerErrors(form) {
    form.querySelectorAll("[data-valmsg-for]").forEach(message => {
        message.textContent = "";
        message.classList.remove("field-validation-error");
        message.classList.add("field-validation-valid");
    });
    form.querySelectorAll(".input-validation-error").forEach(input => {
        input.classList.remove("input-validation-error");
        input.removeAttribute("aria-invalid");
    });
    const summary = form.querySelector("[data-valmsg-summary='true']");
    if (summary) {
        summary.replaceChildren();
        summary.classList.remove("validation-summary-errors");
        summary.classList.add("validation-summary-valid");
    }
    form.querySelector("[data-food-item-form-message]")?.remove();
}
function showServerErrors(form, errors) {
    const globalErrors = [];
    Object.entries(errors).forEach(([field, messages]) => {
        const fieldMessages = Array.isArray(messages) ? messages : [messages];
        if (!field) {
            globalErrors.push(...fieldMessages);
            return;
        }
        const validationMessage = [...form.querySelectorAll("[data-valmsg-for]")]
            .find(element => element.dataset.valmsgFor === field);
        if (validationMessage) {
            validationMessage.textContent = fieldMessages.join(" ");
            validationMessage.classList.remove("field-validation-valid");
            validationMessage.classList.add("field-validation-error");
        } else {
            globalErrors.push(...fieldMessages);
        }
        const input = [...form.elements].find(element => element.name === field);
        if (input) {
            input.classList.add("input-validation-error");
            input.setAttribute("aria-invalid", "true");
        }
    });
    if (globalErrors.length > 0) {
        const summary = form.querySelector("[data-valmsg-summary='true']");
        if (summary) {
            const list = document.createElement("ul");
            globalErrors.forEach(message => {
                const item = document.createElement("li");
                item.textContent = message;
                list.append(item);
            });
            summary.replaceChildren(list);
            summary.classList.remove("validation-summary-valid");
            summary.classList.add("validation-summary-errors");
        } else {
            showFormMessage(form, globalErrors.join(" "));
        }
    }
}
function showFormMessage(form, message) {
    let status = form.querySelector("[data-food-item-form-message]");
    if (!status) {
        status = document.createElement("div");
        status.dataset.foodItemFormMessage = "";
        status.className = "alert alert-danger";
        status.setAttribute("role", "alert");
        form.prepend(status);
    }
    status.textContent = message;
}