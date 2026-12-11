import com.jinchuan.app.E2eeCrypto;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.security.cert.X509Certificate;
import java.util.*;
import javax.net.ssl.*;

/**
 * Real JVM end-to-end interop probe: exercises Android's exact E2eeCrypto.java
 * against the live Python TransferServer over HTTPS (both normal & simulated Cloudflare tunnel).
 */
public class E2eeJavaProbe {
    static String cookie = "";
    static SSLContext trustAllLocal;

    static HttpsURLConnection open(String urlStr, String method, String hostHeader, boolean cfHeaders, boolean sendE2ee) throws Exception {
        HttpsURLConnection conn = (HttpsURLConnection) new URL(urlStr).openConnection(Proxy.NO_PROXY);
        conn.setSSLSocketFactory(trustAllLocal.getSocketFactory());
        conn.setHostnameVerifier((h, s) -> true);
        conn.setRequestMethod(method);
        if (hostHeader != null) conn.setRequestProperty("Host", hostHeader);
        if (cfHeaders) conn.setRequestProperty("CF-Ray", "test-ray-123");
        if (sendE2ee) conn.setRequestProperty("X-JC-E2EE", "1");
        if (!cookie.isEmpty()) conn.setRequestProperty("Cookie", cookie);
        return conn;
    }

    static String readAll(InputStream in) throws Exception {
        if (in == null) return "";
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        byte[] buf = new byte[4096];
        int n;
        while ((n = in.read(buf)) != -1) out.write(buf, 0, n);
        return out.toString("UTF-8");
    }

    static String extractStr(String json, String key) {
        String needle = "\"" + key + "\"";
        int idx = json.indexOf(needle);
        if (idx < 0) return "";
        int colon = json.indexOf(':', idx + needle.length());
        int q1 = json.indexOf('"', colon + 1);
        int q2 = json.indexOf('"', q1 + 1);
        return json.substring(q1 + 1, q2);
    }

    public static void main(String[] args) throws Exception {
        String base = args[0];       // https://127.0.0.1:<port>
        String pairToken = args[1];
        String hostCookie = args[2];
        String tunnelHost = args[3]; // simulated-tunnel.trycloudflare.com
        System.setProperty("sun.net.http.allowRestrictedHeaders", "true");

        trustAllLocal = SSLContext.getInstance("TLS");
        trustAllLocal.init(null, new TrustManager[]{new X509TrustManager() {
            public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
            public void checkClientTrusted(X509Certificate[] c, String a) {}
            public void checkServerTrusted(X509Certificate[] c, String a) {}
        }}, new SecureRandom());

        // 1) Plaintext pair over tunnel MUST be blocked (403)
        {
            HttpsURLConnection c = open(base + "/api/pair", "POST", tunnelHost, true, false);
            byte[] b = ("{\"token\":\"" + pairToken + "\"}").getBytes(StandardCharsets.UTF_8);
            c.setDoOutput(true);
            c.setRequestProperty("Content-Type", "application/json");
            c.setFixedLengthStreamingMode(b.length);
            try (OutputStream o = c.getOutputStream()) { o.write(b); }
            int code = c.getResponseCode();
            if (code != 403) throw new AssertionError("Expected 403 for non-E2EE tunnel pair, got " + code);
            System.out.println("PASS tunnel blocks non-E2EE pairing (403)");
        }

        // 2) Full ECDH P-256 + HKDF-SHA256 + SAS pairing over simulated tunnel
        KeyPair kp = E2eeCrypto.generateKeyPair();
        byte[] myPubDer = kp.getPublic().getEncoded();
        String myPubB64 = Base64.getEncoder().encodeToString(myPubDer);

        String pendingId, proof, serverPubB64, serverSas;
        {
            HttpsURLConnection c = open(base + "/api/pair", "POST", tunnelHost, true, false);
            byte[] b = ("{\"token\":\"" + pairToken + "\",\"deviceName\":\"JavaProbe\",\"clientPubKey\":\"" + myPubB64 + "\"}").getBytes(StandardCharsets.UTF_8);
            c.setDoOutput(true);
            c.setRequestProperty("Content-Type", "application/json");
            c.setFixedLengthStreamingMode(b.length);
            try (OutputStream o = c.getOutputStream()) { o.write(b); }
            int code = c.getResponseCode();
            String resp = readAll(code < 400 ? c.getInputStream() : c.getErrorStream());
            if (code != 202) throw new AssertionError("ECDH pair failed: " + code + " " + resp);
            pendingId = extractStr(resp, "pending");
            proof = extractStr(resp, "proof");
            serverPubB64 = extractStr(resp, "serverPubKey");
            serverSas = extractStr(resp, "sas");
        }

        byte[] serverPubDer = Base64.getDecoder().decode(serverPubB64);
        byte[] e2eeKey = E2eeCrypto.deriveSessionKey(kp.getPrivate(), serverPubDer, pairToken);
        String clientSas = E2eeCrypto.computeSasCode(serverPubDer, myPubDer, pendingId);
        if (!clientSas.equals(serverSas) || clientSas.length() != 6) {
            throw new AssertionError("SAS mismatch! client=" + clientSas + " server=" + serverSas);
        }
        System.out.println("PASS Python <-> Java ECDH P-256 + HKDF-SHA256 + 6-digit SAS match: " + clientSas);

        // Host approves pairing locally
        {
            HttpsURLConnection c = open(base + "/api/approve/" + pendingId, "POST", null, false, false);
            c.setRequestProperty("Cookie", hostCookie);
            c.setDoOutput(true);
            c.setFixedLengthStreamingMode(0);
            if (c.getResponseCode() != 200) throw new AssertionError("Approve failed");
        }

        String deviceId, deviceSecret;
        {
            HttpsURLConnection c = open(base + "/api/pair-status", "POST", tunnelHost, true, false);
            byte[] b = ("{\"id\":\"" + pendingId + "\",\"proof\":\"" + proof + "\"}").getBytes(StandardCharsets.UTF_8);
            c.setDoOutput(true);
            c.setRequestProperty("Content-Type", "application/json");
            c.setFixedLengthStreamingMode(b.length);
            try (OutputStream o = c.getOutputStream()) { o.write(b); }
            int code = c.getResponseCode();
            String resp = readAll(code < 400 ? c.getInputStream() : c.getErrorStream());
            if (code != 200) throw new AssertionError("pair-status failed: " + code + " " + resp);
            String sc = c.getHeaderField("Set-Cookie");
            cookie = sc.split(";")[0];
            deviceId = extractStr(resp, "deviceId");
            deviceSecret = extractStr(resp, "deviceSecret");
        }

        // 3) Plaintext /api/state over tunnel MUST be blocked (403)
        {
            HttpsURLConnection c = open(base + "/api/state", "GET", tunnelHost, true, false);
            int code = c.getResponseCode();
            if (code != 403) throw new AssertionError("Expected 403 for plaintext /api/state over tunnel, got " + code);
            System.out.println("PASS tunnel blocks plaintext /api/state (403)");
        }

        // 4) E2EE encrypted /api/messages (Java encrypt -> Python decrypt) + /api/state (Python encrypt -> Java decrypt)
        String secretMsg = "端到端机密消息 🔐 123456";
        {
            String inner = "{\"id\":\"11111111111111111111111111111111\",\"text\":\"" + secretMsg + "\"}";
            String[] enc = E2eeCrypto.encryptJson(e2eeKey, inner, "msg");
            String envelope = "{\"e2ee\":1,\"nonce\":\"" + enc[0] + "\",\"data\":\"" + enc[1] + "\"}";
            if (envelope.contains("端到端机密消息")) throw new AssertionError("Plaintext leaked in wire message!");
            HttpsURLConnection c = open(base + "/api/messages", "POST", tunnelHost, true, true);
            byte[] b = envelope.getBytes(StandardCharsets.UTF_8);
            c.setDoOutput(true);
            c.setRequestProperty("Content-Type", "application/json");
            c.setFixedLengthStreamingMode(b.length);
            try (OutputStream o = c.getOutputStream()) { o.write(b); }
            if (c.getResponseCode() != 201) throw new AssertionError("E2EE message send failed: " + c.getResponseCode());
        }
        {
            HttpsURLConnection c = open(base + "/api/state", "GET", tunnelHost, true, true);
            int code = c.getResponseCode();
            String wire = readAll(c.getInputStream());
            if (code != 200 || wire.contains("端到端机密消息")) throw new AssertionError("Plaintext leaked in /api/state!");
            String dec = E2eeCrypto.decryptJson(e2eeKey, extractStr(wire, "nonce"), extractStr(wire, "data"), "state");
            if (!dec.contains(secretMsg)) throw new AssertionError("Decrypted state missing secret message!");
            System.out.println("PASS E2EE JSON roundtrip (/api/messages + /api/state) zero plaintext on wire");
        }

        // 5) E2EE streaming file upload (600 KB across 3 chunks) + encrypted download + byte-for-byte match
        byte[] sampleFile = new byte[600 * 1024 + 137];
        new Random(42).nextBytes(sampleFile);
        String secretFilename = "私密合同-绝密.pdf";
        String uploadedId;
        {
            byte[] metaUtf8 = ("{\"name\":\"" + secretFilename + "\",\"size\":" + sampleFile.length + "}").getBytes(StandardCharsets.UTF_8);
            long wireLen = E2eeCrypto.calcEncryptedStreamLength(metaUtf8.length, sampleFile.length);
            HttpsURLConnection c = open(base + "/api/upload?e2ee=1", "POST", tunnelHost, true, true);
            c.setDoOutput(true);
            c.setRequestProperty("Content-Type", "application/octet-stream");
            c.setFixedLengthStreamingMode(wireLen);
            try (OutputStream out = c.getOutputStream()) {
                E2eeCrypto.encryptFileStream(e2eeKey, metaUtf8, new ByteArrayInputStream(sampleFile), sampleFile.length, out, null);
            }
            int code = c.getResponseCode();
            String wire = readAll(code < 400 ? c.getInputStream() : c.getErrorStream());
            if (code != 201 || wire.contains(secretFilename)) throw new AssertionError("E2EE upload failed or leaked filename: " + code);
            String dec = E2eeCrypto.decryptJson(e2eeKey, extractStr(wire, "nonce"), extractStr(wire, "data"), "upload");
            uploadedId = extractStr(dec, "id");
        }
        {
            HttpsURLConnection c = open(base + "/api/files/" + uploadedId, "GET", tunnelHost, true, true);
            int code = c.getResponseCode();
            String disp = c.getHeaderField("Content-Disposition");
            if (code != 200 || !"1".equals(c.getHeaderField("X-JC-E2EE")) || (disp != null && disp.contains("私密"))) {
                throw new AssertionError("E2EE download header leaked or failed: " + code + " " + disp);
            }
            ByteArrayOutputStream decOut = new ByteArrayOutputStream();
            String metaJson = E2eeCrypto.decryptFileStream(e2eeKey, c.getInputStream(), decOut, null);
            if (!metaJson.contains(secretFilename) || !Arrays.equals(sampleFile, decOut.toByteArray())) {
                throw new AssertionError("E2EE downloaded file mismatch!");
            }
            System.out.println("PASS E2EE streaming file upload & download (600 KiB / 3 chunks, zero filename/data leak on wire)");
        }

        // 6) Tunnel reconnect MUST reject raw deviceSecret (403) and ACCEPT zero-leak HMAC proof (200)
        cookie = "";
        {
            HttpsURLConnection c = open(base + "/api/reconnect", "POST", tunnelHost, true, false);
            byte[] b = ("{\"deviceId\":\"" + deviceId + "\",\"deviceSecret\":\"" + deviceSecret + "\"}").getBytes(StandardCharsets.UTF_8);
            c.setDoOutput(true);
            c.setRequestProperty("Content-Type", "application/json");
            c.setFixedLengthStreamingMode(b.length);
            try (OutputStream o = c.getOutputStream()) { o.write(b); }
            if (c.getResponseCode() != 403) throw new AssertionError("Expected 403 for raw deviceSecret over tunnel, got " + c.getResponseCode());
        }
        {
            long ts = System.currentTimeMillis() / 1000L;
            String nonce = "nonceabcdef123456";
            String hm = E2eeCrypto.computeReconnectProof(e2eeKey, deviceId, ts, nonce);
            HttpsURLConnection c = open(base + "/api/reconnect", "POST", tunnelHost, true, false);
            byte[] b = ("{\"deviceId\":\"" + deviceId + "\",\"ts\":" + ts + ",\"nonce\":\"" + nonce + "\",\"proof\":\"" + hm + "\"}").getBytes(StandardCharsets.UTF_8);
            c.setDoOutput(true);
            c.setRequestProperty("Content-Type", "application/json");
            c.setFixedLengthStreamingMode(b.length);
            try (OutputStream o = c.getOutputStream()) { o.write(b); }
            if (c.getResponseCode() != 200) throw new AssertionError("Zero-leak HMAC reconnect failed: " + c.getResponseCode());
            // Replay of exact same nonce MUST fail (401)!
            HttpsURLConnection c2 = open(base + "/api/reconnect", "POST", tunnelHost, true, false);
            c2.setDoOutput(true);
            c2.setRequestProperty("Content-Type", "application/json");
            c2.setFixedLengthStreamingMode(b.length);
            try (OutputStream o = c2.getOutputStream()) { o.write(b); }
            if (c2.getResponseCode() != 401) throw new AssertionError("Expected 401 on replayed reconnect nonce, got " + c2.getResponseCode());
            System.out.println("PASS zero-leak HMAC reconnect + anti-replay nonce + raw secret blocked on tunnel");
        }
    }
}
