---
description: "NCode.Identity C# conventions for secret bytes and text, buffers and binary encodings."
applyTo: "src/NCode.Identity.Secrets*/**/*.cs,src/NCode.Identity.Cryptography*/**/*.cs,src/NCode.Identity.OpenId.Accounts*/**/*.cs,src/NCode.Identity.OpenId.Client/**/*.cs,src/NCode.Identity.OpenId.Authentication/Tokens/**/*.cs,src/NCode.Identity.Bff/Sessions/**/*.cs,src/**/Passwords/**/*.cs,src/**/Protection/**/*.cs,src/**/SecretProtection/**/*.cs,src/**/KeyWrapping/**/*.cs,src/**/*Secret*.cs,src/**/*Protector*.cs,src/**/*Credential*.cs,src/**/*Digest*.cs"
---

# C# conventions: secrets

NCode.Identity's rules for secret bytes and text, buffers and binary encodings. They add to
[`csharp-production.instructions.md`](csharp-production.instructions.md), whose legend and precedence they share.

- 👁 **Handle credential and secret bytes in a pinned, zeroed-on-return buffer.** Encode a password or secret into a
  `BufferFactory.Rent(…, isSensitive: true, out Memory<byte>)` rental via `SecureEncoding.UTF8` (`NCode.Buffers`) —
  never a raw `ArrayPool<byte>` + manual `CryptographicOperations.ZeroMemory`, never a bare
  `SecureMemoryPool<byte>.Shared` rental, and never a plain `Encoding.UTF8.GetBytes` that leaves the plaintext lingering
  on the GC heap. Encode/decode **once** at the earliest boundary and thread the sensitive payload as
  `ReadOnlyMemory<byte>` through the (async) call chain rather than re-encoding a `string` in a leaf method. A secret
  that enters from configuration (already an unavoidable managed `string`) is supplied **pre-encoded** (Base64Url) and
  decoded straight into the secure buffer, so a raw process-memory snapshot does not expose the plaintext directly. See
  [ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md).
- 👁 **Use the rental helper for the source.** `BufferFactory.RentRandom`, `RentBytes`/`RentChars` on `SecureEncoding`,
  `BinaryTextEncoding.RentDecoded`/`RentEncoded`, `CreatePooledStream` and `PooledTextBuilder` replace a rental followed
  by a fill, encode, decode or copy; a secret kept in a field is a `Secret<T>`, and random bytes are never drawn with
  `RandomNumberGenerator.GetBytes(int)`. Random bytes wanted as text come from `BinaryTextEncoding.CreateRandomString`
  for a public value, `CreateRandomSecret` for a secret and `TryCreateRandom`/`TryCreateRandomUtf8` for the caller's
  span, never from a rental that is filled and encoded by hand. A scratch span whose length is known only at run time
  comes from `BufferFactory.RentOrStack`, on the stack within a limit and rented past it; a value framed by its
  four-byte big-endian length is written or hashed through `LengthPrefixed`; and a `TryExport…` style call retried with
  a larger destination until it fits goes through `BufferWriter.WriteWithGrowth`. See
  [ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md).
- 👁 **Zero a secret `stackalloc` with `GetSecureLifetime()`, and compare secret text with `FixedTimeEquals<T>`.** Write
  `using var keyLifetime = key.GetSecureLifetime();` (`NCode.Buffers`) right after the `stackalloc`, never a `try` and
  `finally` that calls `CryptographicOperations.ZeroMemory`; `ZeroMemory` stays for an array an API returned and for a
  caller's destination after a failure. Compare two `char` spans with
  `CryptographicOperations.FixedTimeEquals<char>(expected, actual)`, never through `MemoryMarshal.AsBytes`. See
  [ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md).
- ✅ **Binary text goes only through `BinaryTextEncoding`.** Base64, base64url and hexadecimal text is encoded, decoded,
  validated and sized only through `BinaryTextEncoding` (`NCode.Buffers`), and base64url only in
  `BinaryTextFormat.Base64UrlStrict`, which refuses padding, whitespace, a one-character remainder and non-zero trailing
  bits and writes the same unpadded text it reads. `EncodeToString` and `DecodeToArray` serve a public value only; a
  secret goes through `RentDecoded`/`RentEncoded`, through `TryDecode`/`TryEncode` into a sensitive buffer, or through
  `WriteDecoded`/`WriteEncoded` to a sensitive writer. A `Try…` member returns `false` only for a short destination:
  invalid text throws `FormatException`, which the call site maps to its own error. `BannedSymbols.Encoding.txt` fails
  the build (`RS0030`) on every member of `System.Buffers.Text.Base64Url` and `System.Buffers.Text.Base64`, on every
  Base64 and hexadecimal member of `System.Convert` and on `BinaryTextFormat.Base64Url` in every project, tests
  included, and no type suppresses it. See
  [ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md).
- ✅ **Encode and decode text only through a strict encoding.** Use `SecureEncoding.UTF8` / `SecureEncoding.ASCII`
  (`NCode.Buffers`), which throw on invalid input, never `Encoding.UTF8`, `Encoding.ASCII` or `Encoding.Default`, which
  substitute `?` or U+FFFD silently. An overload that takes no encoding (`File.ReadAllText(path)`,
  `new StreamReader(stream)`, `new StringContent(text)`) is replaced by the one that takes `SecureEncoding.UTF8`;
  `TypedResults.Text`/`Content` always pass `contentEncoding: SecureEncoding.UTF8`, except a media type without a
  charset parameter (`application/jwt`), which is written through `Utf8TextResults.Create`. See
  [ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md).
- 👁 **Prefer `Span<byte>` / `ReadOnlyMemory<byte>` / `IBufferWriter<byte>` over `byte[]` for binary and key material.**
  A producer writes into a caller-supplied writer — `void Export…<TWriter>(ref TWriter destination) where TWriter :
  IBufferWriter<byte>, allows ref struct` (as in `SymmetricSecretKey.ExportPrivateKey` /
  `AsymmetricSecretKey.ExportSubjectPublicKeyInfo`) — instead of returning a freshly-allocated `byte[]`; inputs are
  `ReadOnlySpan<byte>` / `ReadOnlyMemory<byte>`. Rent a pooled writer with
  `BufferFactory.CreateContiguousBufferWriter(isSensitive:)` when the data is read as one span, and
  `BufferFactory.CreatePooledBufferWriter(isSensitive:)` when it is read segment by segment (`NCode.Buffers` over
  `Nerdbank.Streams`), not a bare `ArrayBufferWriter<byte>`, `ArrayPool<T>.Shared` or `MemoryPool<T>.Shared` —
  `isSensitive: true` for secrets (pinned, zeroed `SecureMemoryPool`), `false` for non-secret bytes.
  `BufferFactory.CreateArrayBufferWriter()` is the writer for output that is never secret (public keys, wrapped keys, a
  user's own document). `BannedSymbols.Buffers.txt` fails the build (`RS0030`) on the bare pools, `ArrayBufferWriter<T>`
  and `Sequence<T>` constructors in every project but the test projects. Read a multi-segment sequence segment by
  segment or with `SequenceReader<byte>`, and take one contiguous span with `GetSpanLease(isSensitive:)` only when a
  consumer needs it — never manual concatenation or `.ToArray()`. This is the general convention for all
  byte-array/memory/buffer usage; existing `byte[]` surfaces migrate incrementally. See
  [project-template ADR-0112](../../docs/decisions/project-template/0112-binary-data-uses-spans-pooled-buffers-and-cleared-secrets.md)
  and
  [ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md).
- 👁 **Allocate a `byte[]` only when an external API demands an array, and then rent or pin it.** A rented buffer
  (`BufferFactory.Rent(…, isSensitive:, out …)`, `CreatePooledBufferWriter(isSensitive:)`) or a small, fixed
  `stackalloc` is the default for every transient; a secret held by an object or across an `await` is a sensitive rental
  held as an `IDisposable` lease beside the `Memory<byte>` it returned
  (`BufferFactory.Rent(…, isSensitive: true, out Memory<byte>)`, a pinned secure-pool array zeroed when returned),
  because `BufferFactory.CreatePinnedArray` returns a `ref struct` for synchronous, method-local use only; never a bare
  array or `GC.AllocateArray`. An API that needs an array gets one from a rental via `MemoryMarshal.TryGetArray`.
  `new byte[]`, `.ToArray()`, `ArrayBufferWriter<T>` and `MemoryStream` appear only at an API that requires them (an SDK
  request stream), over a rented or pinned array. An interface method's output is a `Span<T>`/`Memory<T>` with a
  returned count, or a generic `ref TWriter … allows ref struct` writer with a sizing method beside it
  (`IAesKeyWrap.WrapKey` with `GetEncryptedContentKeySizeBytes`); Moq proxies such methods. See
  [ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md).
  `BufferFactory.Rent`'s `out` span or memory is exactly the requested length — never slice it back to that length — and
  the `out Span<T>` overload is the default; take `out Memory<T>` only for a buffer stored in a field or used across an
  `await`. A writable `Span<T>` or `Memory<T>` parameter is a destination whose size the caller knows before the call —
  a fixed size, a sizing member beside it, or a length the caller chooses — and a method whose output can be shorter
  returns the count it wrote; output whose size the caller cannot know goes to a `ref TWriter` writer. A helper that
  rents a buffer, fills it and hands it to its caller returns the lease and a read-only view, `out ReadOnlySpan<T>`, or
  `out ReadOnlyMemory<T>` across an `await`, as `CommonJoseEncoder.EncodeUtf8` does; only `BufferFactory.Rent` and the
  `BinaryTextEncoding` rentals hand back a writable one.
- 👁 **Parse a fixed-segment token (compact JWS or JWE) without allocating its parts.** Split it with
  `MemoryExtensions.Split` into a `stackalloc Range[segmentCount + 1]` — never `string.Split` — and reject any count but
  `segmentCount`: the spare slot makes extra segments count past it instead of folding into the last range. The JWS
  signing input is the original text up to the end of the payload (`token.AsSpan(..ranges[1].End)`), never a
  re-concatenated string. Decode each base64url segment with `BinaryTextEncoding.TryDecode` in
  `BinaryTextFormat.Base64UrlStrict` into a `BufferFactory.Rent` buffer sized by `BinaryTextEncoding.GetDecodedLength`:
  `Base64UrlStrict` throws `FormatException` on an invalid length, an illegal character, `=` padding, whitespace or
  non-zero trailing bits, so a successful decode fills that buffer exactly and needs no slice by `bytesWritten`. A sync
  helper does the span work when the caller is `async` (`ClientAssertionClientAuthenticationHandler`). See
  [ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md).
- 👁 **Sensitive text is never a `string`.** Read a key or secret file as bytes into a secure buffer (`File.OpenHandle`
  and `RandomAccess.Read`) and decode it from UTF-8; write sensitive XML with an `XmlWriter` over a sensitive pooled
  writer and read it back with an `XmlReader` over that buffer; transform identifiers on hot paths into rented `char`
  spans (`MemoryExtensions.ToLowerInvariant(source, destination)`) instead of allocating strings. A `string` is produced
  only for a non-secret value at a storage or wire boundary — an envelope stored in a text column, a persisted
  identifier — exactly once, written in place by `BufferFactory.CreateString` (`NCode.Buffers`), whose action writes
  through a `FixedSpanBufferWriter<char>` and which throws unless the action wrote every character, so no `'\0'`
  remainder is ever persisted — never by renting a `char` buffer and copying it out with `new string(span)`. Pass span
  inputs through an `internal readonly ref struct` state (`CreateString`'s `TState` allows ref structs) and
  `ReadOnlyMemory<T>` inputs through a value tuple. See
  [ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md)
  and
  [ADR-1235](../../docs/decisions/1235-stored-secrets-and-grant-payloads-are-protected-by-a-key-hierarchy-under-an-external-root-key.md).
- 👁 **Cryptographic and numeric hot-path primitives are optimized aggressively; readability is secondary there.** Inner
  loops of the math/crypto primitives (field, scalar, and group arithmetic; encoders; constant-time helpers) should use
  every applicable trick —
  `[MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]`, manual unrolling of
  tiny fixed-count (e.g. 4/5-limb) loops, `stackalloc`, `MemoryMarshal`/`Unsafe` `ref`-based **zero-copy**
  reinterpretation (`MemoryMarshal.Cast<byte, T>`, `MemoryMarshal.AsBytes`, with a JIT-constant
  `BitConverter.IsLittleEndian` guard for portability), and bounds-check elision — even when the result is dense and
  harder to read, to minimize allocations and branches. **Two constraints override speed and are never traded away:**
  (1) constant-time code must not gain a data-dependent branch or memory access from any optimization; (2) correctness
  is pinned by test vectors / differential tests that must stay green. This is a deliberate, scoped exception to the
  clean-code rules of `csharp-production.instructions.md` §6, limited to performance-critical primitives. A new
  optimization of a primitive is justified by a benchmark in `benchmarks/<Package>.Benchmarks`, whose before and after
  numbers the pull request quotes
  ([project-template ADR-0112](../../docs/decisions/project-template/0112-binary-data-uses-spans-pooled-buffers-and-cleared-secrets.md)).
  See
  [ADR-1266](../../docs/decisions/1266-binary-data-uses-bufferfactory-rentals-with-explicit-sensitivity-and-text-only-strict-encodings.md)
  and
  [ADR-1386](../../docs/decisions/1386-primitives-are-benchmarked-in-a-project-the-build-compiles-and-nothing-runs.md).
