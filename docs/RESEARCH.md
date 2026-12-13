# Research notes

Before building D.Orlo's PDF Markup Pro (December 2026) we looked at the best-known PDF editors to see which features people rely on, and at what users complain about. These notes explain the choices behind the app. They are a summary of public pages (vendor sites, help pages, review sites and user forums), not a lab test, and products change, so check the sources for current details.

## What the paid editors offer

| Product | Price model (at the time) | Known for |
|---|---|---|
| Adobe Acrobat Pro | Subscription, about US$300–360 a year depending on region and billing; early-cancellation fee on annual plans | Editing text and pictures in place, redaction, comments, page tools, OCR, compare, forms; AI assistant in the higher tiers |
| Foxit PDF Editor | Subscription, about US$130 a year | Editing, redaction, good OCR; reviewers mention a learning curve |
| PDF-XChange Editor | One-time licence | Fast, lots of markup tools; reviewers call it less user-friendly |
| Nitro PDF | Subscription per user | Business editing and e-signing |
| Bluebeam Revu | Subscription (construction/engineering) | The richest markup set: clouds, callouts, arrows, a "Tool Chest" of saved markup styles, custom stamps, measurements |
| PDF24 Creator, Xodo (free) | Free | Basic editing and page tools; limits on OCR or editing existing text |

### Features we took

- **Edit the text that's already on the page** (Acrobat, Foxit, PDF-XChange): click a line and type, keeping the original font.
- **Edit pictures and shapes on the page**: move, resize, delete.
- **Real redaction** that removes content, plus **search-and-redact** for patterns like emails and phone numbers (Acrobat Pro).
- **The full markup set** (Bluebeam, PDF-XChange): highlight, underline, strike-out, pen, highlighter, shapes, line, arrow, **cloud**, note, text box, stamps.
- **Saved tool styles** (Bluebeam's Tool Chest): every tool remembers its last style, and you can save presets.
- **Custom stamps with name and date**, **saved signatures** (typed, drawn or picture).
- **Comments list** with filter and export (Acrobat, Bluebeam).
- **Page thumbnails** with drag-to-reorder, turn, insert, extract and delete.
- **OCR** to make scans searchable (Acrobat, Foxit).
- **Flatten** markups into the page before sending.

## What people complain about

| Complaint | Where it comes from | What we did |
|---|---|---|
| Subscription price and a large early-cancellation fee (half the remaining term on annual plans) | Adobe community threads, Trustpilot | Free and open source |
| AI Assistant pop-ups and banners that come back after being turned off, settings spread across several preference pages | Adobe community threads (2025–2026) | No AI features, no pop-ups, no banners |
| New interface hides tools; persistent pop-ups | Adobe community threads | Every tool on one toolbar, one letter each |
| Slow, crashes, bloated | Adobe community threads | Single portable `.exe`, no background services |
| "Font not available" when editing text; text gets swapped to a different font | Adobe help page and community threads | Reuse the embedded font where possible; 100+ bundled look-alike fonts matched by name (e.g. Helvetica Neue → Inter/Roboto, Futura → Jost, Myriad → Source Sans 3); the app shows which font it used |
| Free tools add a watermark or a paywall when you export | Free-tool reviews and developer posts | No watermark, no limits |
| Free online editors upload your documents to their servers; sign-up required | Reviews, TechRepublic, developer posts | Works fully offline, no account |
| Steep learning curve | G2 reviews of Foxit and PDF-XChange | One settings bar for the current tool, tooltips with shortcuts, welcome screen that lists what you can do |

## Sources

- Adobe Acrobat features and pricing: <https://www.adobe.com/products/acrobatpro/index.html>, <https://helpx.adobe.com/acrobat/desktop/faq.html>
- Adobe help, "No available system font" when editing: <https://helpx.adobe.com/acrobat/kb/error-no-available-system-font.html>
- Adobe community, font not available when editing: <https://community.adobe.com/t5/acrobat-discussions/font-not-available-or-can-t-be-used-in-editing/m-p/12023987>
- Adobe community, cancellation fee: <https://community.adobe.com/questions-9/unreasonable-cancellation-fee-1282919>
- Adobe community, AI pop-ups: <https://community.adobe.com/questions-9/annoying-ai-pop-up-1305111>, <https://community.adobe.com/t5/acrobat-discussions/stop-with-the-ai-user-prompts-in-acrobat-it-s-getting-ridiculous/m-p/15153169>
- Adobe community, new UI pop-ups and missing options: <https://community.adobe.com/questions-9/critical-usability-issues-with-the-new-acrobat-pro-ui-persistent-pop-ups-and-missing-page-layout-options-1645111>
- G2 comparisons: <https://www.g2.com/compare/foxit-pdf-editor-vs-pdf-xchange-editor>, <https://www.g2.com/compare/nitro-pdf-vs-pdf-xchange-editor>
- Capterra, PDF-XChange reviews: <https://www.capterra.com/p/170838/PDF-XChange/reviews/>
- Bluebeam Revu markup tools (Georgia DOT quick reference): <https://www.dot.ga.gov/PartnerSmart/Training/Documents/Bluebeam/QRG%20-%20Bluebeam%20Revu%20-%20General%20Markup%20Tools.pdf>
- Roundups: <https://www.techradar.com/best/free-pdf-editor>, <https://www.pcworld.com/article/407214/best-pdf-editors-reviewed-and-rated.html>
- Free-tool complaints: <https://www.producthunt.com/p/only-pdf-editor/what-s-the-one-thing-you-hate-most-about-free-pdf-tools>, <https://dev.to/techrex/i-was-tired-of-free-pdf-editors-that-upload-files-and-add-watermarks-so-i-built-a-client-side-7jm>
- Comparison grid (README), December 2026: Adobe plans <https://www.adobe.com/acrobat/pricing/compare-versions.html>, Foxit pricing and versions <https://foxit.com/pdf-editor/pricing/>, <https://foxit.com/pdf-editor/version-history.html>, PDF-XChange product comparison <https://pdf-xchange.com/pdf-xchange-products-comparison-chart>, PDF24 Creator <https://tools.pdf24.org/en/creator>
