package com.jinchuan.app;

import java.io.*;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.security.spec.*;
import java.util.*;
import javax.crypto.*;
import javax.crypto.spec.*;

/**
 * Pure-Java implementation of JinChuan E2EE v1:
 * - Ephemeral ECDH on NIST P-256 (X.509 SPKI DER)
 * - RFC 5869 HKDF-SHA256 key derivation
 * - 6-digit MITM-resistant SAS verification code
 * - AES-256-GCM authenticated JSON envelopes & JCE1 streaming file encryption
 */
public final class E2eeCrypto {
    public static final byte[] MAGIC = new byte[]{'J', 'C', 'E', '1'};
    public static final int CHUNK_PLAIN = 256 * 1024;
    public static final int NONCE_LEN = 12;
    public static final int TAG_LEN = 16;
    private static final SecureRandom RNG = new SecureRandom();

    public interface ProgressCallback {
        void onProgress(long plainBytes) throws IOException;
    }

    public static KeyPair generateKeyPair() throws Exception {
        KeyPairGenerator kpg = KeyPairGenerator.getInstance("EC");
        kpg.initialize(new ECGenParameterSpec("secp256r1"), RNG);
        return kpg.generateKeyPair();
    }

    public static byte[] deriveSessionKey(PrivateKey myPriv, byte[] peerPubDer, String pairToken) throws Exception {
        PublicKey peerPub = KeyFactory.getInstance("EC").generatePublic(new X509EncodedKeySpec(peerPubDer));
        KeyAgreement ka = KeyAgreement.getInstance("ECDH");
        ka.init(myPriv);
        ka.doPhase(peerPub, true);
        byte[] shared = ka.generateSecret();
        byte[] salt = MessageDigest.getInstance("SHA-256").digest(pairToken.getBytes(StandardCharsets.UTF_8));
        // RFC 5869 HKDF-SHA256: Extract
        byte[] prk = hmacSha256(salt, shared);
        // Expand (L = 32 == HashLen -> single block T(1) = HMAC(PRK, info || 0x01))
        byte[] info = "jinchuan-e2ee-v1".getBytes(StandardCharsets.US_ASCII);
        byte[] expandInput = new byte[info.length + 1];
        System.arraycopy(info, 0, expandInput, 0, info.length);
        expandInput[info.length] = 0x01;
        return hmacSha256(prk, expandInput);
    }

    public static String computeSasCode(byte[] hostPubDer, byte[] clientPubDer, String requestId) throws Exception {
        MessageDigest sha = MessageDigest.getInstance("SHA-256");
        sha.update("jinchuan-sas-v1|".getBytes(StandardCharsets.US_ASCII));
        sha.update(hostPubDer);
        sha.update(clientPubDer);
        sha.update(requestId.getBytes(StandardCharsets.US_ASCII));
        byte[] d = sha.digest();
        long v = (((long) (d[0] & 0xFF) << 24)
            | ((long) (d[1] & 0xFF) << 16)
            | ((long) (d[2] & 0xFF) << 8)
            | (d[3] & 0xFF)) % 1000000L;
        return String.format(Locale.ROOT, "%06d", v);
    }

    public static String computeReconnectProof(byte[] e2eeKey, String deviceId, long tsSec, String nonce) throws Exception {
        String msg = "jinchuan-reconnect-v1|" + deviceId + "|" + tsSec + "|" + nonce;
        byte[] mac = hmacSha256(e2eeKey, msg.getBytes(StandardCharsets.UTF_8));
        StringBuilder sb = new StringBuilder(mac.length * 2);
        for (byte b : mac) sb.append(String.format(Locale.ROOT, "%02x", b & 0xFF));
        return sb.toString();
    }

    public static String[] encryptJson(byte[] key, String plainJson, String aad) throws Exception {
        byte[] nonce = randomNonce();
        byte[] ct = aesGcmEncrypt(key, nonce, plainJson.getBytes(StandardCharsets.UTF_8), aad.getBytes(StandardCharsets.UTF_8));
        Base64.Encoder enc = Base64.getEncoder();
        return new String[]{enc.encodeToString(nonce), enc.encodeToString(ct)};
    }

    public static String decryptJson(byte[] key, String nonceB64, String dataB64, String aad) throws Exception {
        Base64.Decoder dec = Base64.getDecoder();
        byte[] nonce = dec.decode(nonceB64);
        byte[] ct = dec.decode(dataB64);
        if (nonce.length != NONCE_LEN || ct.length < TAG_LEN) throw new IOException("端到端加密数据长度无效");
        byte[] plain = aesGcmDecrypt(key, nonce, ct, aad.getBytes(StandardCharsets.UTF_8));
        return new String(plain, StandardCharsets.UTF_8);
    }

    public static long calcEncryptedStreamLength(int metaPlainLen, long plainSize) {
        long total = 4L + 4L + NONCE_LEN + metaPlainLen + TAG_LEN;
        if (plainSize > 0) {
            long full = plainSize / CHUNK_PLAIN;
            long rem = plainSize % CHUNK_PLAIN;
            total += full * (4L + NONCE_LEN + CHUNK_PLAIN + TAG_LEN);
            if (rem > 0) total += 4L + NONCE_LEN + rem + TAG_LEN;
        }
        total += 4L; // trailing 0-length EOF marker
        return total;
    }

    public static void encryptFileStream(byte[] key, byte[] metaUtf8, InputStream plainIn, long plainSize,
                                         OutputStream wireOut, ProgressCallback cb) throws Exception {
        byte[] metaNonce = randomNonce();
        byte[] metaCt = aesGcmEncrypt(key, metaNonce, metaUtf8, "file-meta".getBytes(StandardCharsets.US_ASCII));
        wireOut.write(MAGIC);
        writeIntBE(wireOut, metaCt.length);
        wireOut.write(metaNonce);
        wireOut.write(metaCt);

        byte[] buf = new byte[CHUNK_PLAIN];
        long seq = 0;
        long total = 0;
        while (total < plainSize) {
            int want = (int) Math.min(CHUNK_PLAIN, plainSize - total);
            int got = readChunk(plainIn, buf, want);
            if (got <= 0) throw new IOException("读取源文件中断");
            byte[] slice = (got == buf.length) ? buf : Arrays.copyOf(buf, got);
            byte[] nonce = randomNonce();
            byte[] ct = aesGcmEncrypt(key, nonce, slice, chunkAad(seq));
            writeIntBE(wireOut, ct.length);
            wireOut.write(nonce);
            wireOut.write(ct);
            total += got;
            seq++;
            if (cb != null) cb.onProgress(total);
        }
        writeIntBE(wireOut, 0);
        wireOut.flush();
    }

    public static String decryptFileStream(byte[] key, InputStream wireIn, OutputStream plainOut,
                                           ProgressCallback cb) throws Exception {
        byte[] magic = readExact(wireIn, 4);
        if (!Arrays.equals(magic, MAGIC)) throw new IOException("加密文件头无效");
        int metaCtLen = readIntBE(wireIn);
        if (metaCtLen < TAG_LEN || metaCtLen > 8192) throw new IOException("加密文件元数据长度异常");
        byte[] metaNonce = readExact(wireIn, NONCE_LEN);
        byte[] metaCt = readExact(wireIn, metaCtLen);
        String metaJson = new String(aesGcmDecrypt(key, metaNonce, metaCt, "file-meta".getBytes(StandardCharsets.US_ASCII)), StandardCharsets.UTF_8);

        long seq = 0;
        long total = 0;
        while (true) {
            int ctLen = readIntBE(wireIn);
            if (ctLen == 0) break;
            if (ctLen < TAG_LEN || ctLen > CHUNK_PLAIN + TAG_LEN) throw new IOException("加密数据块长度异常");
            byte[] nonce = readExact(wireIn, NONCE_LEN);
            byte[] ct = readExact(wireIn, ctLen);
            byte[] plain = aesGcmDecrypt(key, nonce, ct, chunkAad(seq));
            plainOut.write(plain);
            total += plain.length;
            seq++;
            if (cb != null) cb.onProgress(total);
        }
        return metaJson;
    }

    private static byte[] chunkAad(long seq) {
        byte[] prefix = "file-chunk-".getBytes(StandardCharsets.US_ASCII);
        ByteBuffer bb = ByteBuffer.allocate(prefix.length + 8);
        bb.put(prefix);
        bb.putLong(seq);
        return bb.array();
    }

    private static byte[] hmacSha256(byte[] key, byte[] data) throws Exception {
        Mac mac = Mac.getInstance("HmacSHA256");
        mac.init(new SecretKeySpec(key, "HmacSHA256"));
        return mac.doFinal(data);
    }

    private static byte[] randomNonce() {
        byte[] n = new byte[NONCE_LEN];
        RNG.nextBytes(n);
        return n;
    }

    private static byte[] aesGcmEncrypt(byte[] key, byte[] nonce, byte[] plain, byte[] aad) throws Exception {
        Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.ENCRYPT_MODE, new SecretKeySpec(key, "AES"), new GCMParameterSpec(128, nonce));
        if (aad != null) c.updateAAD(aad);
        return c.doFinal(plain);
    }

    private static byte[] aesGcmDecrypt(byte[] key, byte[] nonce, byte[] ct, byte[] aad) throws Exception {
        Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
        c.init(Cipher.DECRYPT_MODE, new SecretKeySpec(key, "AES"), new GCMParameterSpec(128, nonce));
        if (aad != null) c.updateAAD(aad);
        return c.doFinal(ct);
    }

    private static void writeIntBE(OutputStream out, int v) throws IOException {
        out.write((v >>> 24) & 0xFF);
        out.write((v >>> 16) & 0xFF);
        out.write((v >>> 8) & 0xFF);
        out.write(v & 0xFF);
    }

    private static int readIntBE(InputStream in) throws IOException {
        byte[] b = readExact(in, 4);
        return ((b[0] & 0xFF) << 24) | ((b[1] & 0xFF) << 16) | ((b[2] & 0xFF) << 8) | (b[3] & 0xFF);
    }

    private static int readChunk(InputStream in, byte[] buf, int maxLen) throws IOException {
        int off = 0;
        while (off < maxLen) {
            int n = in.read(buf, off, maxLen - off);
            if (n < 0) break;
            off += n;
        }
        return off;
    }

    private static byte[] readExact(InputStream in, int count) throws IOException {
        byte[] out = new byte[count];
        int off = 0;
        while (off < count) {
            int n = in.read(out, off, count - off);
            if (n < 0) throw new IOException("加密传输中断，请重试");
            off += n;
        }
        return out;
    }
}
