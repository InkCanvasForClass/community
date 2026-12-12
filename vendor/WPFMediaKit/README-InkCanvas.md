# InkCanvas WPFMediaKit fork

This copy is based on `Sascha-L/WPF-MediaKit` commit
`86381b358f1cddb9f6d47c3158d32f38ed4d5dd6` and remains licensed under
the Microsoft Public License in `License.txt`.

The `EasiCamera` application is not included in this repository. Its
camera pipeline was used only as a behavioral reference for the local
WPFMediaKit changes.

Local changes:

- target `net10.0-windows10.0.19041.0`;
- use `DirectShowLib.Net` 3.0.0;
- add optional LAV Video Decoder insertion;
- prefer MJPG for compressed camera previews when the device supports it;
- fall back to the system decoder and the normal DirectShow render path when
  LAV or the selected compressed media type is unavailable.

## Third-party dependencies

`DirectShowLib.Net` 3.0.0 is consumed as an unmodified NuGet dependency under
the GNU Lesser General Public License 2.1. Its license text is retained at
`ThirdParty/DirectShowLib-LICENSE.txt` and copied to build outputs as
`DirectShowLib-License.txt`.
