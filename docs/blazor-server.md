# Blazor Server: how this app actually runs

## The two halves of a page

Blazor Server lets you write UI in C# instead of JavaScript. The trade is *where* the code runs:

1. **Prerendering** — a normal HTTP request. The server builds the component, renders it to HTML and
   sends it. No interactivity yet; this is what `curl http://localhost:5123/cves` sees.
2. **The circuit** — the browser then opens a persistent SignalR (WebSocket) connection back to the
   same server process. Component instances for that user live on the server for as long as the tab
   is open. Clicks and keystrokes are messages *over that connection*; the server re-renders and
   sends back only the DOM diff.

`Program.cs` *enables* the capability, and each page *opts in*:

```csharp
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();     // server interactivity is available
...
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();     // circuits may be created for it
```

```razor
@page "/cves"
@rendermode InteractiveServer              // …and this page uses it
```

`@rendermode InteractiveServer` is what turns a static page into a live component, so every page with
a button or form needs it. `Home.razor` deliberately omits it: it only renders counts and links, so a
plain prerendered page (no circuit, no WebSocket) is cheaper. Other modes you will meet later:
`StaticServer` (prerender only, explicit), WebAssembly (the .NET runtime in the browser), and Hybrid.

> This is easy to get wrong: a page without a render mode still returns HTTP 200 and shows all its
> HTML, but every `@onclick` and `EditForm` silently does nothing, because there is no circuit to
> receive the events. Check with a browser click, not with `curl`.

**Consequence worth internalising:** with Interactive Server the user's component state lives in
server memory and the connection is stateful. That is why there is a `ReconnectModal` in the layout
(the browser lost the WebSocket; the circuit may still be alive) and why scaling out requires
sticky sessions or a Redis backplane for the circuit state.

## Page lifecycle, as used in this app

```csharp
protected override async Task OnInitializedAsync()   // once per component instance
    => await LoadAsync();                            // /cves: first data load

protected override async Task OnParametersSetAsync()  // once, then on every route change
{
    _cve = await Cves.GetByIdAsync(Id);              // /cves/{id}, /cves/{id}/edit
    if (_cve is null) Navigation.NavigateTo("/cves");
}
```

- `OnInitializedAsync` runs **twice** for an interactive page: once during prerender, once when the
  circuit attaches. That is normal and why loading data there is safe but should be idempotent.
- `OnParametersSetAsync` is the right hook when the route supplies an id: navigating from
  `/cves/1` to `/cves/2` reuses the component instance, so `OnInitializedAsync` would *not* run
  again — parameters would stay stale.
- After any async work triggered by a UI event, Blazor re-renders automatically. After async work
  from a non-UI context (a timer, a feed callback) you must call `StateHasChanged()` yourself.

## Data-driven rendering

Every list page renders `null`-first, so a half-loaded page never throws:

```razor
@if (_rows is null)      { <p><em>Loading…</em></p> }
else if (_rows.Count == 0) { <div class="alert alert-secondary">No CVEs match…</div> }
else                     { <table>…</table> }
```

Because prerendering awaits `OnInitializedAsync`, the HTML from `/cves` already contains the rows —
that is why the README's smoke test can `curl` the page and grep for CVE ids.

## `@bind` and its modifiers

```razor
<input class="form-control" @bind="_search" @bind:event="oninput" @bind:after="ApplyFilters" />
```

- `@bind` is shorthand for a `value` + `onchange` pair; the C# field is updated, then the component
  re-renders.
- `@bind:event="oninput"` moves the update from "blur" to "every keystroke".
- `@bind:after="ApplyFilters"` runs a method after the value is set — that is how search works
  without a single line of JavaScript or `debounce` helper. (For a real app you would debounce to
  avoid a query per keystroke; here the dataset is tiny and the query is indexed.)

For components that do not participate in plain HTML binding there are the `Input*` helpers —
`InputText`, `InputSelect`, `InputNumber`, `InputDate`, `InputTextArea` — which bind into an
`EditContext` so validation applies. `InputSelect` is necessary because a native `<select>` cannot
convert a string form value into an enum:

```razor
<InputSelect class="form-select" @bind-Value="_model.Severity">
    @foreach (var s in Enum.GetValues<Severity>())
    {
        <option value="@s">@s</option>
    }
</InputSelect>
```

## Form validation without a controller

```razor
<EditForm Model="_model" OnValidSubmit="SubmitAsync">
    <DataAnnotationsValidator />
    ...
    <ValidationSummary />
</EditForm>
```

`DataAnnotationsValidator` reflects over the model (`Models/Cve.cs`: `[Required]`, `[RegularExpression]`
on `CveId`, `[Range(0, 10)]` on `CvssScore`, `[StringLength]`) and enforces them on the server as the
form posts through the circuit. `OnValidSubmit` only fires when everything passes, and
`ValidationSummary` prints what failed. Client-side attribute enforcement (the `Microsoft.AspNetCore.Components.DataAnnotations.Validation`
package) is not installed — the point is that validation is server-authoritative here.

Anything the annotations cannot express — "this CVE id already exists" — is a database constraint,
surfaced as an `InvalidOperationException` from `CveService` and shown in the page:

```csharp
try { var created = await Cves.AddAsync(_model); Navigation.NavigateTo($"/cves/{created.Id}"); }
catch (InvalidOperationException ex) { _error = ex.Message; _saving = false; }
```

## Two-click delete instead of `confirm()`

A browser dialog would require JS interop, so the delete button swaps into an inline confirmation
using the row's id:

```razor
@if (_confirmDeleteId == cve.Id)
{
    <button class="btn btn-sm btn-danger" @onclick="() => ConfirmDeleteAsync(cve.Id)">Yes</button>
    <button class="btn btn-sm btn-outline-secondary" @onclick="() => _confirmDeleteId = null">No</button>
}
else
{
    <button class="btn btn-sm btn-outline-danger" @onclick="() => _confirmDeleteId = cve.Id">Delete</button>
}
```

The whole interaction is state plus a re-render — a good illustration of why Blazor needs almost no
JavaScript for this kind of UI.

## What is *not* here

- **No `@ref` component references or `IJSRuntime` calls.** The only JS in the project is the
  template's reconnect modal and Bootstrap.
- **No `rendermode` mixing** (per-page interactive/static), no streaming rendering, no `RenderFragment`
  composition tricks, no custom components — those are the next things to explore once this slice is
  comfortable.
- **No `CascadingAuthenticationState` / authorization**: see README "Deliberately not here".

## Reading

- Blazor server lifecycle & render modes: learn.microsoft.com → *ASP.NET Core Blazor rendering and
  rerender*, *ASP.NET Core Blazor render modes*
- SignalR under the hood: *ASP.NET Core Blazor SignalR guidance* (the default 32 KB message size and
  timeouts matter if you ever render large tables)
