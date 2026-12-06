window.mercAuth = window.mercAuth || {};
window.mercAuth.copyText = async function (text) {
  await navigator.clipboard.writeText(text);
};

// Keep the native disclosure usable with the keyboard and after Blazor navigation.
document.addEventListener("click", event => {
  for (const menu of document.querySelectorAll(".merc-shell__menu[open]")) {
    if (!menu.contains(event.target) || event.target.closest("a")) {
      menu.open = false;
    }
  }
});

document.addEventListener("keydown", event => {
  if (event.key !== "Escape") return;
  const menu = document.querySelector(".merc-shell__menu[open]");
  if (!menu) return;
  menu.open = false;
  menu.querySelector("summary").focus();
});
