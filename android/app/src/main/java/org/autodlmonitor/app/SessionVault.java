package org.autodlmonitor.app;

import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;

import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import java.util.Arrays;

import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

final class SessionVault {
    private static final String ALIAS = "org.autodlmonitor.session";
    private static final String TRANSFORMATION = "AES/GCM/NoPadding";
    private final SharedPreferences preferences;

    SessionVault(Context context) {
        preferences = context.getApplicationContext().getSharedPreferences("encrypted_session", Context.MODE_PRIVATE);
    }

    synchronized String load() {
        String data = preferences.getString("ciphertext", null);
        String iv = preferences.getString("iv", null);
        if (data == null || iv == null) return null;
        byte[] plaintext = null;
        try {
            KeyStore store = keyStore();
            SecretKey key = (SecretKey) store.getKey(ALIAS, null);
            if (key == null) return null;
            Cipher cipher = Cipher.getInstance(TRANSFORMATION);
            cipher.init(Cipher.DECRYPT_MODE, key, new GCMParameterSpec(128, Base64.decode(iv, Base64.NO_WRAP)));
            plaintext = cipher.doFinal(Base64.decode(data, Base64.NO_WRAP));
            return MarketClient.normalizeAuthorization(new String(plaintext, StandardCharsets.UTF_8));
        } catch (Exception ex) {
            return null;
        } finally {
            if (plaintext != null) Arrays.fill(plaintext, (byte) 0);
        }
    }

    synchronized boolean save(String authorization) {
        String value = MarketClient.normalizeAuthorization(authorization);
        if (value == null) return false;
        byte[] plaintext = value.getBytes(StandardCharsets.UTF_8);
        try {
            Cipher cipher = Cipher.getInstance(TRANSFORMATION);
            cipher.init(Cipher.ENCRYPT_MODE, keyForEncryption());
            byte[] ciphertext = cipher.doFinal(plaintext);
            return preferences.edit()
                    .putString("ciphertext", Base64.encodeToString(ciphertext, Base64.NO_WRAP))
                    .putString("iv", Base64.encodeToString(cipher.getIV(), Base64.NO_WRAP))
                    .commit();
        } catch (Exception ex) {
            return false;
        } finally {
            Arrays.fill(plaintext, (byte) 0);
        }
    }

    synchronized void clear() {
        preferences.edit().clear().commit();
        try { keyStore().deleteEntry(ALIAS); }
        catch (Exception ignored) {}
    }

    private static KeyStore keyStore() throws Exception {
        KeyStore store = KeyStore.getInstance("AndroidKeyStore");
        store.load(null);
        return store;
    }

    private static SecretKey keyForEncryption() throws Exception {
        SecretKey key = (SecretKey) keyStore().getKey(ALIAS, null);
        if (key != null) return key;
        KeyGenerator generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
        generator.init(new KeyGenParameterSpec.Builder(ALIAS,
                KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build());
        return generator.generateKey();
    }
}
