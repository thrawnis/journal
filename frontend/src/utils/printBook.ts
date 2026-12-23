/**
 * Printing just the book: the book's element is marked `data-print-book` and each element above it `data-print-path`;
 * index.css hides everything else beside that path when printing (like focus mode). Returns the undo.
 */
export function markForPrint(el: HTMLElement): () => void {
  el.setAttribute('data-print-book', '');
  const path: HTMLElement[] = [];
  for (let p = el.parentElement; p; p = p.parentElement) { p.setAttribute('data-print-path', ''); path.push(p); }
  document.documentElement.setAttribute('data-book', '');
  return () => {
    el.removeAttribute('data-print-book');
    path.forEach(p => p.removeAttribute('data-print-path'));
    document.documentElement.removeAttribute('data-book');
  };
}
