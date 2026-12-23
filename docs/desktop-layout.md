# Desktop layout checks

The Windows, Linux and macOS asset routers inject the shared `desktop-shell.js` and `desktop-theme.css` from `src/EarPC.App/WebAssets/`. Linux applies `linux-theme.css` last. Keep device markup in the pinned ear-web checkout unchanged.

## Equalizer

Some device pages place Custom after the preset grid. The desktop shell moves the original buttons into one group in document order because ear-web selects them by index. Keep the chart and `#custom_eq_indicator` outside that group. The model script controls indicator visibility.

Check the actual rendered pages in both themes and on either side of the 980 px layout breakpoint.

| Device page suffix | What to check |
| --- | --- |
| `one` | Four presets stay balanced in two rows. |
| `cleffa` | Custom has the same width as the other four buttons. |
| `twos` | Six presets form two rows at desktop width. Switching away from Custom hides gain values. |
| `donphan`, `gligar` | The final row stays centered. A hidden Dirac preset stays hidden. |
| `flaaffy` | Quick Settings and EQ remain accessible without a second carousel page. |

## Touch controls

Ear-web replaces the header placeholder with live artwork. Desktop gesture navigation hides the hardware view and keeps the model's gesture-loading handlers. The upstream transition targets the entire page and schedules a reveal after 500 ms, so calling it can cover the controls again after Back.

1. Open each available bud on `twos`. Verify the label and scroll the list. Back should stay visible, with no artwork behind the rows.
2. Press Back immediately, wait a second and repeat on the other side. Check that EQ and noise controls stay visible and usable throughout.
3. Check case and dial controls on supported devices such as `espeon` and `igglybuff`. Returning to a bud should restore its own rows.

## Windows Settings

At 940 and 820 px window widths, switch themes, then toggle WRAP with a long log line. Verify equal segments, a centered selection, and a horizontal scrollbar only when wrapping is off and content overflows.

The Windows portable executable accepts `--mock-bt-test` for an automated connection and dashboard smoke test. It does not exercise the full model matrix or confirm physical device behavior.
