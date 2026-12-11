import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;

/**
 * Запускает tw.com.aten.ikvm.KVMMain с аргументами из файла.
 * Нужен потому, что один из аргументов JNLP — многострочный PEM-сертификат,
 * а командная строка Windows такие аргументы передаёт ненадёжно.
 *
 * Аргументы в файле разделены последовательностью: перевод строки, NUL, перевод строки.
 */
public class LaunchKVM {
    public static void main(String[] a) throws Exception {
        String all = new String(Files.readAllBytes(Paths.get(a[0])), StandardCharsets.UTF_8);
        String[] args = all.split("\n\u0000\n", -1);
        System.out.println("args count = " + args.length);
        Class<?> c = Class.forName("tw.com.aten.ikvm.KVMMain");
        c.getMethod("main", String[].class).invoke(null, (Object) args);
    }
}
