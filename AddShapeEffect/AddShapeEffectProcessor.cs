using AddShapeEffect.ForVideoEffectChain;
using System.Collections.Immutable;
using System.Numerics;
using Vortice.Direct2D1;
using Vortice.Direct2D1.Effects;
using Vortice.Mathematics;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Player;
using YukkuriMovieMaker.Player.Video;
using YukkuriMovieMaker.Player.Video.Effects;
using YukkuriMovieMaker.Plugin.Effects;
using YukkuriMovieMaker.Plugin.Shape;

namespace AddShapeEffect
{
    internal class AddShapeEffectProcessor : IVideoEffectProcessor
    {
        readonly AddShapeEffect item;
        readonly IGraphicsDevicesAndContext devices;
        readonly VideoEffectChainNode chain;

        DisposeCollector disposer = new();
        bool isFirst = true;
        IShapeParameter? shapeParameter;
        IShapeSource? shapeSource;
        ID2D1Image? currentInput;
        ImmutableList<IVideoEffect> currentEffects = ImmutableList<IVideoEffect>.Empty;

        private readonly Transform3D transformEffect;
        private readonly Opacity opacityEffect;
        private readonly Transform3D inputTransformEffect;
        private readonly AlphaMask alphaMaskEffect;
        private readonly Composite compositeEffect;
        private readonly Vortice.Direct2D1.Effects.Blend blendEffect;
        private readonly AffineTransform2D outputPassthrough;
        private readonly DrawingEffect drawingBakeEffect;

        public ID2D1Image Output { get; }

        public AddShapeEffectProcessor(IGraphicsDevicesAndContext devices, AddShapeEffect item)
        {
            chain = new VideoEffectChainNode(devices);
            this.item = item;
            this.devices = devices;

            transformEffect = new Transform3D(devices.DeviceContext);
            disposer.Collect(transformEffect);

            opacityEffect = new Opacity(devices.DeviceContext);
            disposer.Collect(opacityEffect);

            inputTransformEffect = new Transform3D(devices.DeviceContext);
            disposer.Collect(inputTransformEffect);

            alphaMaskEffect = new AlphaMask(devices.DeviceContext);
            disposer.Collect(alphaMaskEffect);

            compositeEffect = new Composite(devices.DeviceContext);
            disposer.Collect(compositeEffect);

            blendEffect = new Vortice.Direct2D1.Effects.Blend(devices.DeviceContext);
            disposer.Collect(blendEffect);

            outputPassthrough = new AffineTransform2D(devices.DeviceContext);
            disposer.Collect(outputPassthrough);

            drawingBakeEffect = new DrawingEffect(devices);
            disposer.Collect(drawingBakeEffect);

            Output = outputPassthrough.Output;
            disposer.Collect(Output);
        }

        public DrawDescription Update(EffectDescription effectDescription)
        {
            var Frame = effectDescription.ItemPosition.Frame;
            var length = effectDescription.ItemDuration.Frame;
            var FPS = effectDescription.FPS;

            if (currentEffects != item.Effects)
            {
                currentEffects = item.Effects;
                chain.UpdateChain(currentEffects);
            }

            ID2D1Image? shapeOutputImage = null;
            ID2D1Image? transformedShapeImage = null;
            DrawDescription descAfterChain = effectDescription.DrawDescription;

            if (currentInput == null)
            {
                outputPassthrough.SetInput(0, null, true);
                return effectDescription.DrawDescription;
            }

            var currentInputBounds = devices.DeviceContext.GetImageLocalBounds(currentInput);

            {
                var shapeParameter = item.ShapeParameter;
                if (isFirst || this.shapeParameter != shapeParameter)
                {
                    if (shapeSource is not null) { disposer.RemoveAndDispose(ref shapeSource); }
                    if (shapeParameter != null)
                    {
                        shapeSource = shapeParameter.CreateShapeSource(devices);
                        disposer.Collect(shapeSource);
                    }
                    isFirst = false;
                    this.shapeParameter = shapeParameter;
                }

                if (shapeSource is not null)
                {
                    shapeSource.Update(effectDescription);
                    shapeOutputImage = shapeSource.Output;
                }
            }

            if (shapeOutputImage != null)
            {
                DrawDescription neutralDrawDescription = effectDescription.DrawDescription with
                {
                    Draw = Vector3.Zero,
                    Zoom = Vector2.One,
                    Rotation = Vector3.Zero,
                    Camera = Matrix4x4.Identity,
                    Opacity = 1.0,
                    Invert = false,
                };

                chain.SetInput(shapeOutputImage);
                descAfterChain = chain.UpdateOutput(effectDescription, neutralDrawDescription);
                ID2D1Image imageAfterChain = chain.Output;

                drawingBakeEffect.SetInput(imageAfterChain);
                drawingBakeEffect.Update(effectDescription with { DrawDescription = descAfterChain });
                ID2D1Image bakedShapeImage = drawingBakeEffect.Output;

                var bakedBounds = devices.DeviceContext.GetImageLocalBounds(bakedShapeImage);
                bool bakedBoundsValid =
                    float.IsFinite(bakedBounds.Left) && float.IsFinite(bakedBounds.Right) &&
                    float.IsFinite(bakedBounds.Top) && float.IsFinite(bakedBounds.Bottom);

                var rawBounds = bakedBoundsValid ? bakedBounds : devices.DeviceContext.GetImageLocalBounds(shapeOutputImage);
                bool boundsValid =
                    float.IsFinite(rawBounds.Left) && float.IsFinite(rawBounds.Right) &&
                    float.IsFinite(rawBounds.Top) && float.IsFinite(rawBounds.Bottom);

                float shapeWidth = boundsValid ? Math.Max(1f, rawBounds.Right - rawBounds.Left) : 1f;
                float shapeHeight = boundsValid ? Math.Max(1f, rawBounds.Bottom - rawBounds.Top) : 1f;
                float shapeCenterX = boundsValid ? (rawBounds.Left + rawBounds.Right) / 2f : 0f;
                float shapeCenterY = boundsValid ? (rawBounds.Top + rawBounds.Bottom) / 2f : 0f;

                bool inputBoundsValid =
                    float.IsFinite(currentInputBounds.Left) && float.IsFinite(currentInputBounds.Right) &&
                    float.IsFinite(currentInputBounds.Top) && float.IsFinite(currentInputBounds.Bottom);

                float inputLeft = inputBoundsValid ? currentInputBounds.Left : 0f;
                float inputRight = inputBoundsValid ? currentInputBounds.Right : 0f;
                float inputTop = inputBoundsValid ? currentInputBounds.Top : 0f;
                float inputBottom = inputBoundsValid ? currentInputBounds.Bottom : 0f;

                var x = (float)item.X.GetValue(Frame, length, FPS);
                var y = (float)item.Y.GetValue(Frame, length, FPS);
                var z = (float)item.Z.GetValue(Frame, length, FPS);
                var rotX = (float)item.RotationX.GetValue(Frame, length, FPS);
                var rotY = (float)item.RotationY.GetValue(Frame, length, FPS);
                var rotZ = (float)item.RotationZ.GetValue(Frame, length, FPS);
                var zoomItem = Math.Max(0.0001f, (float)item.Zoom.GetValue(Frame, length, FPS) / 100.0f);
                var zoomXItem = (float)item.ZoomX.GetValue(Frame, length, FPS) / 100.0f;
                var zoomYItem = (float)item.ZoomY.GetValue(Frame, length, FPS) / 100.0f;
                var opacityItem = (float)item.Opacity.GetValue(Frame, length, FPS) / 100.0f;

                float leftMargin = (float)item.Left.GetValue(Frame, length, FPS);
                float rightMargin = (float)item.Right.GetValue(Frame, length, FPS);
                float topMargin = (float)item.Top.GetValue(Frame, length, FPS);
                float bottomMargin = (float)item.Bottom.GetValue(Frame, length, FPS);

                float baseHalfWidth = (shapeWidth / 2f) * zoomXItem * zoomItem;
                float baseL = x - baseHalfWidth;
                float baseR = x + baseHalfWidth;

                float targetL = (item.PinLeft && inputBoundsValid) ? (inputLeft + leftMargin) : baseL;
                float targetR = (item.PinRight && inputBoundsValid) ? (inputRight - rightMargin) : baseR;

                float finalWidth = targetR - targetL;
                float finalScaleX = (shapeWidth > 0) ? (finalWidth / shapeWidth) : 0f;
                float offsetX = (targetL + targetR) / 2f;

                float baseHalfHeight = (shapeHeight / 2f) * zoomYItem * zoomItem;
                float baseT = y - baseHalfHeight;
                float baseB = y + baseHalfHeight;

                float targetT = (item.PinTop && inputBoundsValid) ? (inputTop + topMargin) : baseT;
                float targetB = (item.PinBottom && inputBoundsValid) ? (inputBottom - bottomMargin) : baseB;

                float finalHeight = targetB - targetT;
                float finalScaleY = (shapeHeight > 0) ? (finalHeight / shapeHeight) : 0;
                float offsetY = (targetT + targetB) / 2f;

                if (item.InvertX) finalScaleX *= -1f;
                if (item.InvertY) finalScaleY *= -1f;

                if (MathF.Abs(finalScaleX) < 0.0001f) finalScaleX = finalScaleX < 0f ? -0.0001f : 0.0001f;
                if (MathF.Abs(finalScaleY) < 0.0001f) finalScaleY = finalScaleY < 0f ? -0.0001f : 0.0001f;

                Matrix4x4 center = Matrix4x4.CreateTranslation(-shapeCenterX, -shapeCenterY, 0f);
                Matrix4x4 scale = Matrix4x4.CreateScale(finalScaleX, finalScaleY, 1.0f);
                Matrix4x4 rotXMat = Matrix4x4.CreateRotationX((float)MathHelper.ToRadians(rotX));
                Matrix4x4 rotYMat = Matrix4x4.CreateRotationY((float)MathHelper.ToRadians(rotY));
                Matrix4x4 rotZMat = Matrix4x4.CreateRotationZ((float)MathHelper.ToRadians(rotZ));

                float cameraDistance = 1000.0f;
                float clampedZ = Math.Min(z, cameraDistance - 1.0f);
                Matrix4x4 perspective = Matrix4x4.Identity;
                perspective.M34 = -1.0f / cameraDistance;
                Matrix4x4 translation = Matrix4x4.CreateTranslation(offsetX, offsetY, clampedZ);

                Matrix4x4 finalTransform = center * scale * rotXMat * rotYMat * rotZMat * translation * perspective;

                transformEffect.SetInput(0, bakedShapeImage, true);
                transformEffect.TransformMatrix = finalTransform;

                var mode = item.IsDot ? Transform3DInterpolationMode.NearestNeighbor : Transform3DInterpolationMode.Linear;
                transformEffect.SetValue((int)Transform3DProperties.InterpolationMode, mode);

                using (var transformOut = transformEffect.Output)
                {
                    opacityEffect.SetInput(0, transformOut, true);
                }
                opacityEffect.SetValue(0, opacityItem);

                transformedShapeImage = opacityEffect.Output;
            }
            else
            {
                chain.ClearInput();
                transformedShapeImage = null;
            }
            ID2D1Image? compositeInput1 = transformedShapeImage;
            if (item.IsClippingEnabled && compositeInput1 != null)
            {
                alphaMaskEffect.SetInput(0, compositeInput1, true);
                using (var inputOut = inputTransformEffect.Output)
                {
                    alphaMaskEffect.SetInput(1, inputOut, true);
                }
                compositeInput1.Dispose();
                compositeInput1 = alphaMaskEffect.Output;
            }
            else
            {
                alphaMaskEffect.SetInput(0, null, true);
                alphaMaskEffect.SetInput(1, null, true);
            }

            using var inputTransformOut = inputTransformEffect.Output;
            if (compositeInput1 != null)
            {
                bool drawShapeInFront;
                if (item.IsAlwaysFront)
                {
                    drawShapeInFront = true;
                }
                else if (item.IsZOrderDrawing)
                {
                    float shapeZForOrder = (float)item.Z.GetValue(Frame, length, FPS);
                    drawShapeInFront = shapeZForOrder > 0f;
                }
                else
                {
                    drawShapeInFront = !item.IsBack;
                }

                ID2D1Image bg = drawShapeInFront ? inputTransformOut : compositeInput1;
                ID2D1Image fg = drawShapeInFront ? compositeInput1 : inputTransformOut;
                var blendMode = item.BlendMode;
                if (blendMode.IsCompositionEffect())
                {
                    compositeEffect.Mode = blendMode.ToD2DCompositionMode();
                    compositeEffect.SetInput(0, bg, true);
                    compositeEffect.SetInput(1, fg, true);
                    using var composited = compositeEffect.Output;
                    outputPassthrough.SetInput(0, composited, true);
                }
                else
                {
                    blendEffect.Mode = blendMode.ToD2DBlendMode();
                    blendEffect.SetInput(0, bg, true);
                    blendEffect.SetInput(1, fg, true);
                    using var blended = blendEffect.Output;
                    outputPassthrough.SetInput(0, blended, true);
                }
                compositeInput1.Dispose();
            }
            else
            {
                outputPassthrough.SetInput(0, inputTransformOut, true);
            }
            return effectDescription.DrawDescription;
        }

        public void ClearInput()
        {
            currentInput = null;
            outputPassthrough.SetInput(0, null, true);
            compositeEffect.SetInput(0, null, true);
            compositeEffect.SetInput(1, null, true);
            blendEffect.SetInput(0, null, true);
            blendEffect.SetInput(1, null, true);
            drawingBakeEffect.ClearInput();
            inputTransformEffect.SetInput(0, null, true);
            transformEffect.SetInput(0, null, true);
            opacityEffect.SetInput(0, null, true);
            alphaMaskEffect.SetInput(0, null, true);
            alphaMaskEffect.SetInput(1, null, true);
            if (shapeSource is not null) { disposer.RemoveAndDispose(ref shapeSource); }
            isFirst = true;
            shapeParameter = null;
            currentEffects = ImmutableList<IVideoEffect>.Empty;
            chain.ClearInput();
        }

        public void Dispose()
        {
            disposer.Dispose();
            chain.Dispose();
        }

        public void SetInput(ID2D1Image? input)
        {
            currentInput = input;
            inputTransformEffect.SetInput(0, input, true);
            currentEffects = item.Effects;
            chain.UpdateChain(currentEffects);
        }
    }
}