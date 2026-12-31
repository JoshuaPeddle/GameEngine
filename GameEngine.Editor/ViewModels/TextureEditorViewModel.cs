using Avalonia.Media.Imaging;
using GameEngine.Editor.Models;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.Services;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Unit = ReactiveUI.Primitives.RxVoid;

namespace GameEngine.Editor.ViewModels;

public class TextureEditorViewModel : ViewModelBase
{
    public ReactiveCommand<Unit, Unit> OpenImageCommand { get; }
    public ReactiveCommand<Unit, Unit> CloseImageCommand { get; }
    public ReactiveCommand<Unit, Unit> ImportTextureCommand { get; }

    private readonly IFilePickerService _filePickerService;
    private readonly AssetEditorViewModel _parentViewModel;
    private Task<Bitmap>? _image;
    private Uri? _imagePath;
    private double _imageWidth;
    private double _imageHeight;
    private string textureName = string.Empty;

    public TextureEditorViewModel(IFilePickerService filePickerService, AssetEditorViewModel parentViewModel)
    {
        _filePickerService = filePickerService;
        _parentViewModel = parentViewModel;
        OpenImageCommand = ReactiveCommand.CreateFromTask(OpenImage);
        CloseImageCommand = ReactiveCommand.CreateFromTask(CloseImage);
        ImportTextureCommand = ReactiveCommand.CreateFromTask(ImportTexture);
        Textures.CollectionChanged += (_, _) => LookForWanted();
    }

    private string? _wanted;

    /// <summary>
    /// Shows the texture made from a file, now or as soon as it is in the list: somebody else has
    /// only just written it.
    /// </summary>
    public void ShowPicture(string file)
    {
        _wanted = file;
        LookForWanted();
    }

    private void LookForWanted()
    {
        if (_wanted is not { } wanted || Textures.FirstOrDefault(texture => IsSameFile(texture.Path, wanted)) is not { } found)
            return;

        // It may be replaced by a newer picture in a moment, so it stays wanted.
        SelectedTexture = found;
        _wanted = wanted;
    }

    private static bool IsSameFile(string one, string other) =>
        one.Length > 0 && ConfinedFolder.RealPath(one) == ConfinedFolder.RealPath(other);

    public TextureEditorViewModel() // Designer constructor
    {
        _filePickerService = new FilePickerService();
        _parentViewModel = new AssetEditorViewModel(_filePickerService);
        OpenImageCommand = ReactiveCommand.CreateFromTask(OpenImage);
        CloseImageCommand = ReactiveCommand.CreateFromTask(CloseImage);
        ImportTextureCommand = ReactiveCommand.CreateFromTask(ImportTexture);
        foreach (var texture in new[]
        {
            new Texture { Name = "Texture 1", Path = "path/to/texture1.png", Bitmap = Task.FromResult(new Bitmap("GameEngine.Demo/assets/images/jeep.png")) },
            new Texture { Name = "Texture 2", Path = "path/to/texture2.png", Bitmap = Task.FromResult(new Bitmap("GameEngine.Demo/assets/images/grenade.png")) }
        })
            Textures.Add(texture);
        Image = Task.FromResult(new Bitmap("GameEngine.Demo/assets/images/jeep.png"));
        ImageHeight = 100;
        ImageWidth = 80;
    }

    public Task<Bitmap>? Image
    {
        get => _image;
        set
        {
            this.RaiseAndSetIfChanged(ref _image, value);
            this.RaisePropertyChanged(nameof(ImageDimensions));
            this.RaisePropertyChanged(nameof(ImportButtonEnabled));
            TellWhatIsShown();
        }
    }

    private Texture? _selectedTexture;

    /// <summary>The texture of the game that is looked at, while no new picture is being added.</summary>
    public Texture? SelectedTexture
    {
        get => _selectedTexture;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedTexture, value);
            if (value != null)
                _wanted = null;
            TellWhatIsShown();
            _ = MeasureAsync(value);
        }
    }

    public Task<Bitmap>? Shown => Image ?? SelectedTexture?.Bitmap;

    public bool IsShowingTexture => Image == null && SelectedTexture != null;

    public bool IsShowingNothing => Shown == null;

    private string _selectedDimensions = string.Empty;
    public string SelectedDimensions
    {
        get => _selectedDimensions;
        private set => this.RaiseAndSetIfChanged(ref _selectedDimensions, value);
    }

    private void TellWhatIsShown()
    {
        this.RaisePropertyChanged(nameof(Shown));
        this.RaisePropertyChanged(nameof(IsShowingTexture));
        this.RaisePropertyChanged(nameof(IsShowingNothing));
    }

    private async Task MeasureAsync(Texture? texture)
    {
        SelectedDimensions = string.Empty;
        try
        {
            if (texture?.Bitmap != null && await texture.Bitmap is { } bitmap && SelectedTexture == texture)
                SelectedDimensions = $"{bitmap.PixelSize.Width} x {bitmap.PixelSize.Height}";
        }
        catch (Exception problem) when (problem is System.IO.IOException or ArgumentException)
        {
            SelectedDimensions = "cannot be read";
        }
    }

    public string ImageDimensions => Image != null ? $"{ImageWidth} x {ImageHeight}" : string.Empty;

    public double ImageWidth
    {
        get => _imageWidth;
        set
        {
            this.RaiseAndSetIfChanged(ref _imageWidth, value);
            this.RaisePropertyChanged(nameof(ImageDimensions));
            this.RaisePropertyChanged(nameof(ImageDisplayWidth));
        }
    }

    public double ImageDisplayWidth => ImageWidth < 800 ? ImageWidth : 800;

    public double ImageHeight
    {
        get => _imageHeight;
        set
        {
            this.RaiseAndSetIfChanged(ref _imageHeight, value);
            this.RaisePropertyChanged(nameof(ImageDimensions));
            this.RaisePropertyChanged(nameof(ImageDisplayHeight));
        }
    }

    public double ImageDisplayHeight => ImageHeight < 600 ? ImageHeight : 600;

    public ObservableCollection<Texture> Textures => _parentViewModel.SharedTextures;

    public string TextureName
    {
        get => textureName;
        set
        {
            this.RaiseAndSetIfChanged(ref textureName, value);
            this.RaisePropertyChanged(nameof(ImportButtonEnabled));
        }
    }

    public async Task ImportTexture()
    {
        var texture = new Texture
        {
            Name = TextureName,
            Path = _imagePath?.LocalPath ?? string.Empty,
            Bitmap = Image
        };
        Textures.Add(texture);
        await Reset();
    }

    public async Task OpenImage()
    {
        var filePath = await _filePickerService.PromptForImagePath();
        if (filePath != null)
        {
            _imagePath = new Uri(filePath);
            var bitmap = new Bitmap(filePath);
            Image = Task.FromResult(bitmap);
            ImageWidth = bitmap.PixelSize.Width;
            ImageHeight = bitmap.PixelSize.Height;
        }
    }

    public async Task CloseImage()
    {
        await Reset();
    }

    private async Task Reset()
    {
        if (Image != null)
        {
            await Image;
            Image = null;
        }
        ImageWidth = 0;
        ImageHeight = 0;
        TextureName = string.Empty;
    }

    public bool ImportButtonEnabled => Image != null && !string.IsNullOrWhiteSpace(TextureName);
}
