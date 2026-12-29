// Applies the theme before the first paint, so that the page does not flash: the saved choice, else the one of Windows.
(function () {
  var theme;
  try { theme = localStorage.getItem("berdp-admin-theme"); } catch (e) { /* Storage can be blocked by policy. */ }
  if (theme !== "dark" && theme !== "light") theme = matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
  document.documentElement.setAttribute("data-theme", theme);
})();
