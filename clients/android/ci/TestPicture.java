import java.io.File;
import java.awt.Color;
import java.awt.image.BufferedImage;
import javax.imageio.ImageIO;

/** Synthetic JPEG only. Verify that the rendered display really contains the test signal. */
public class TestPicture {
    private static final int[] COLORS = {0x156FD4, 0x00A884, 0xE06A24, 0x7E47D9, 0xCD345F};
    public static void main(String[] args) throws Exception {
        if (args.length == 0) {
            for (int i=0; i<COLORS.length; ++i) {
                BufferedImage image = new BufferedImage(800,480,BufferedImage.TYPE_INT_RGB);
                var g = image.createGraphics();
                g.setColor(new Color(COLORS[i]));
                g.fillRect(0,0,800,480);
                g.setColor(Color.WHITE);
                g.drawString("PadScreen    /    Android    /    Test session "+(i+1),40,64);
                g.dispose();
                ImageIO.write(image,"jpg",new File("test-frame-"+(i+1)+".jpg"));
            }
        } else {
            var image = ImageIO.read(new File(args[0]));
            var color = new Color(image.getRGB(image.getWidth()/2, image.getHeight()/2));
            var expected = new Color(COLORS[Integer.parseInt(args[1])-1]);
            if (Math.abs(color.getRed()-expected.getRed()) > 18 ||
                Math.abs(color.getGreen()-expected.getGreen()) > 18 ||
                Math.abs(color.getBlue()-expected.getBlue()) > 18)
                throw new AssertionError("Expected session color "+expected+", got "+color);
        }
    }
}
