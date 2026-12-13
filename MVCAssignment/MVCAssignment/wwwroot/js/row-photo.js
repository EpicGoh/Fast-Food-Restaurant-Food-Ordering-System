(() => {
    if (window.rowPhotoReady) return;
    window.rowPhotoReady = true;

    const W = 120, H = 90;

    const tip = document.createElement("img");
    tip.alt = "";
    tip.style.cssText =
        `position:fixed;display:none;width:${W}px;height:${H}px;object-fit:cover;` +
        "border:2px solid #fff;border-radius:6px;box-shadow:0 2px 10px rgba(0,0,0,.35);" +
        "z-index:2000;pointer-events:none;";
    document.body.appendChild(tip);

    // Sit directly above the Notes cell (2nd column); below the row if there is no room above
    const place = row => {
        const rect = (row.cells[1] || row.cells[0]).getBoundingClientRect();
        const above = rect.top - H - 6;

        tip.style.left = Math.min(Math.max(rect.left, 4), window.innerWidth - W - 4) + "px";
        tip.style.top = (above >= 4 ? above : rect.bottom + 6) + "px";
    };

    document.addEventListener("mouseover", event => {
        const row = event.target instanceof Element ? event.target.closest("tr[data-photo]") : null;

        if (!row) {
            tip.style.display = "none";
            return;
        }

        if (tip.getAttribute("src") !== row.dataset.photo) tip.src = row.dataset.photo;
        tip.style.display = "block";
        place(row);
    });

    document.addEventListener("mouseout", event => {
        if (!event.relatedTarget) tip.style.display = "none";
    });

    window.addEventListener("scroll", () => {
        tip.style.display = "none";
    }, true);
})();