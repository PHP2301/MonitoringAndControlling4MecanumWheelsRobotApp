import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;

public class FilmBotJavaCrcTest {
    // Exact CRC16 Modbus algorithm from RobotUdpManager.java
    static int calculateCRC16(byte[] data, int length) {
        int crc = 0xFFFF;
        for (int pos = 0; pos < length; pos++) {
            crc ^= (data[pos] & 0xFF);
            for (int i = 0; i < 8; i++) {
                if ((crc & 0x0001) != 0) {
                    crc >>= 1;
                    crc ^= 0xA001;
                } else {
                    crc >>= 1;
                }
            }
        }
        return crc & 0xFFFF;
    }

    static void putFloatLE(byte[] b, int off, float v) {
        ByteBuffer.wrap(b, off, 4).order(ByteOrder.LITTLE_ENDIAN).putFloat(v);
    }

    public static void main(String[] args) {
        byte[] ascii = "123456789".getBytes(StandardCharsets.US_ASCII);
        if (calculateCRC16(ascii, ascii.length) != 0x4B37) throw new AssertionError("123456789 CRC mismatch");

        byte[] g20 = new byte[21];
        g20[0] = (byte) 0xAA; g20[1] = 0x20;
        g20[2] = 0x02; g20[3] = 0x01; g20[4] = 0x01;
        putFloatLE(g20, 5, 0.5f); putFloatLE(g20, 9, -0.25f); putFloatLE(g20, 13, 0.0f);
        g20[17] = 75;
        int crc20 = calculateCRC16(g20, 18);

        byte[] g21 = new byte[24];
        g21[0] = (byte) 0xAA; g21[1] = 0x21; g21[2] = 42; g21[3] = 0;
        g21[4] = 0x0D; g21[5] = 88;
        putFloatLE(g21, 6, 12.5f); putFloatLE(g21, 10, -3.25f); putFloatLE(g21, 14, 0.5f);
        g21[18] = 2; g21[19] = 7; g21[20] = 0;
        int crc21 = calculateCRC16(g21, 21);

        byte[] g22 = new byte[21];
        g22[0] = (byte) 0xAA; g22[1] = 0x22; g22[2] = 9; g22[3] = 0;
        g22[4] = 0x03; g22[5] = 2;
        g22[6] = 1; g22[7] = 2; g22[8] = 3; g22[9] = (byte) -65; g22[10] = 90; g22[11] = 0;
        g22[12] = 2; g22[13] = 2; g22[14] = 1; g22[15] = (byte) -52; g22[16] = 77; g22[17] = 0;
        int crc22 = calculateCRC16(g22, 18);

        byte[] d47 = new byte[47];
        d47[0] = (byte) 0xAA; d47[1] = 100; d47[2] = 0; d47[3] = 0x03;
        putFloatLE(d47, 28, 1.5f); putFloatLE(d47, 32, -1.5f); putFloatLE(d47, 36, 1.5f); putFloatLE(d47, 40, -1.5f);
        int crc47 = calculateCRC16(d47, 44);

        if (crc20 != 0x58C3 || crc21 != 0x194E || crc22 != 0x1071 || crc47 != 0x4D51) {
            throw new AssertionError(String.format("Java CRC mismatch: %x %x %x %x", crc20, crc21, crc22, crc47));
        }
        System.out.printf("JAVA_CRC_VECTORS_OK crc20=0x%x crc21=0x%x crc22=0x%x crc47=0x%x%n", crc20, crc21, crc22, crc47);
        try {
            Mac mac = Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec("filmbot-test-key".getBytes(StandardCharsets.UTF_8), "HmacSHA256"));
            byte[] raw = mac.doFinal("A|A1|OBSERVER|HEARTBEAT||".getBytes(StandardCharsets.UTF_8));
            StringBuilder sb = new StringBuilder(16);
            for (int i = 0; i < 8; i++) sb.append(String.format(Locale.US, "%02x", raw[i] & 0xFF));
            System.out.println("JAVA_NET09_HMAC_OK mac=" + sb);
        } catch (Exception e) {
            throw new RuntimeException(e);
        }
    }
}
