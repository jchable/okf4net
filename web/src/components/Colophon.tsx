// SPDX-License-Identifier: LGPL-3.0-or-later

export type ColophonVariant = 'full' | 'minimal'

export interface ColophonProps {
  /** 'full' (default) renders the `.links` row; 'minimal' drops it (404 page). */
  variant?: ColophonVariant
}

/**
 * Site footer.
 * Port of `footer.colophon` — full variant: website/index.html:166-176;
 * minimal variant (no `.links` row, shorter notice): website/404.html:56-60.
 */
export default function Colophon({ variant = 'full' }: ColophonProps) {
  if (variant === 'minimal') {
    return (
      <footer className="colophon">
        <div className="frame">
          <p>OKF4net — LGPL-3.0-or-later. An independent implementation, not affiliated with or endorsed by Google.</p>
        </div>
      </footer>
    )
  }

  return (
    <footer className="colophon">
      <div className="frame">
        <div className="links">
          <a href="https://github.com/jchable/okf4net">source</a>
          <a href="https://www.nuget.org/packages?q=OKF4net">nuget</a>
          <a href="https://github.com/jchable/okf4net/blob/main/CHANGELOG.md">changelog</a>
          <a href="https://github.com/open-knowledge-format/open-knowledge-format/blob/main/SPEC.md">okf spec v0.3</a>
          <a href="https://github.com/jchable/okf4net/blob/main/LICENSE">license</a>
        </div>
        <p>
          OKF4net v{__OKF4NET_VERSION__} — LGPL-3.0-or-later. Published packages and the okf binary carry no third-party code; the two
          exceptions, a vendored copy of marked.js (MIT) and three font families (Inter, Inter Tight, Space Mono —
          SIL OFL 1.1), ship only in okf-render (see NOTICE). An independent implementation of Google LLC's Open
          Knowledge Format, not affiliated with or endorsed by Google.
        </p>
      </div>
    </footer>
  )
}
