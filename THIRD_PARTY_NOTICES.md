# Third-party components

LobbyWatch's own code uses the [MIT licence](LICENSE). The Windows ZIP
includes runtime components and licence notices for code adapted into
LobbyWatch. The source repository also includes notices for tools used only
during development.

## Windows ZIP

| Component | Purpose | Licence and notices |
| --- | --- | --- |
| Microsoft Edge WebView2 SDK 1.0.3719.77 | Embedded web content | [BSD 3-Clause](licenses/WebView2-LICENSE.txt) and [notices](licenses/WebView2-NOTICE.txt) |
| [.NET 10 runtime](https://github.com/dotnet/runtime) and [Windows Forms](https://github.com/dotnet/winforms) | Self-contained Windows app | [MIT](licenses/dotnet-LICENSE.txt) and [third-party notices](licenses/dotnet-THIRD-PARTY-NOTICES.txt) |

LobbyWatch also uses the SQLite library provided by Windows (`winsqlite3.dll`).

## Adapted code

The following credits cover code and techniques adapted into LobbyWatch’s
C# libraries. You do not need to install any of these projects.

- **w3gjs**, PBug90, revision `8ccf5463098f1dc88b6938f6fd7483d36352b117`:
  https://github.com/PBug90/w3gjs. Replay record framing and action sizes were
  adapted under the [MIT licence](licenses/w3gjs.txt). LobbyWatch's C# reader adds
  fail-closed framing and a locally verified 10200/7003 action profile. No
  JavaScript runtime or upstream parser is bundled.
- **WC3-Local-API**, Trisard, revision
  `84e74eccf928d84d7f602754bce309b48eebf2c3`:
  https://github.com/Trisard/WC3-Local-API. The browser URL parser in
  `Wc3.SimpleApi` adapts this project's method of recognising session IDs
  by their prefixes. The live connector uses native session discovery.
  LobbyWatch ships its own C# implementation and the [MIT notice](licenses/WC3-Local-API.txt).
- **MapDash**, Dominik Heiss, revision
  `8205b022ddbb4e95ee9244428295bacf0a422dd1`:
  https://github.com/dominikheiss/mapdash. Encoded statstring discovery and
  decoding were adapted under the [MIT licence](licenses/MapDash.txt).
- **StormLib**, Ladislav Zezula. The managed MPQ reader adapts v1 archive
  handling, key detection and decompression from StormLib. Its PKWARE DCL
  explode decoder derives from Ladislav Zezula's `pklib/explode.c`
  (copyright 2003), split from `Pkware.cpp` for compatibility with pklib.
  Its origin string identifies the PKWARE Data Compression Library for Win32
  version 1.11, copyright 1989–1995 PKWARE Inc., patent no. 5,051,745.
  https://github.com/ladislav-zezula/StormLib
- **bzip2/libbzip2**, Julian Seward, version 1.0.5. The managed bzip2
  decoder is an altered port of the decompression code included in StormLib.
  [Upstream licence](https://github.com/libarchive/bzip2/blob/bzip2-1.0.5/LICENSE)

### StormLib licence

```text
The MIT License (MIT)

Copyright (c) 1999-2013 Ladislav Zezula

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

### bzip2 licence

```text
--------------------------------------------------------------------------

This program, "bzip2", the associated library "libbzip2", and all
documentation, are copyright (C) 1996-2007 Julian R Seward.  All
rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions
are met:

1. Redistributions of source code must retain the above copyright
   notice, this list of conditions and the following disclaimer.

2. The origin of this software must not be misrepresented; you must 
   not claim that you wrote the original software.  If you use this 
   software in a product, an acknowledgment in the product 
   documentation would be appreciated but is not required.

3. Altered source versions must be plainly marked as such, and must
   not be misrepresented as being the original software.

4. The name of the author may not be used to endorse or promote 
   products derived from this software without specific prior written 
   permission.

THIS SOFTWARE IS PROVIDED BY THE AUTHOR ``AS IS'' AND ANY EXPRESS
OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
ARE DISCLAIMED.  IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR ANY
DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE
GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS
INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY,
WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

Julian Seward, jseward@bzip.org
bzip2/libbzip2 version 1.0.5 of 10 December 2007

--------------------------------------------------------------------------
```

## Informed by, not included

- **System Informer**'s published source informed the choice of Windows
  handle-query technique. Its code and driver are not included; the handle
  helper is a separate implementation.
- **WC3 Multi-Tool**'s public source helped identify menu protocol event
  names. LobbyWatch’s observer and its state rules are independently implemented.
  No Multi-Tool source or assets are included.

## Development tools (source repository only)

Archive tests use [mpqcli 0.13.0](https://github.com/thegraydot/mpqcli/releases/tag/v0.13.0)
by Thomas Laurenson to create fixtures and compare results with LobbyWatch's
MPQ reader. `tools/fetch_dependencies.py` checks the SHA-256 of each download.
The Windows ZIP excludes mpqcli and its development-only notices.

The mpqcli binary includes StormLib (MIT), CLI11 (BSD 3-Clause) and Stephan
Brumme's hash-library (zlib). See `licenses/mpqcli.txt`, `licenses/StormLib.txt`,
`licenses/CLI11.txt` and `licenses/hash-library.txt` in the source repository.
LobbyWatch uses .NET cryptography for map fingerprints, signed map definitions
and app updates.

## Warcraft III

Warcraft III is a trademark of Blizzard Entertainment. LobbyWatch is not
affiliated with or endorsed by Blizzard Entertainment, and it contains no game
files or assets.
