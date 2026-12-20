using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Emby.Naming.Common;
using Emby.Naming.Video;
using MediaBrowser.Model.IO;

namespace Emby.Naming.AudioBook
{
    /// <summary>
    /// Class used to resolve Name, Year, alternative files and extras from stack of files.
    /// </summary>
    public class AudioBookListResolver
    {
        private readonly NamingOptions _options;
        private readonly AudioBookResolver _audioBookResolver;

        /// <summary>
        /// Initializes a new instance of the <see cref="AudioBookListResolver"/> class.
        /// </summary>
        /// <param name="options">Naming options passed along to <see cref="AudioBookResolver"/> and <see cref="AudioBookNameParser"/>.</param>
        public AudioBookListResolver(NamingOptions options)
        {
            _options = options;
            _audioBookResolver = new AudioBookResolver(_options);
        }

        /// <summary>
        /// Resolves Name, Year and differentiate alternative files and extras from regular audiobook files.
        /// </summary>
        /// <param name="files">List of files related to audiobook.</param>
        /// <returns>Returns IEnumerable of <see cref="AudioBookInfo"/>.</returns>
        public IEnumerable<AudioBookInfo> Resolve(IEnumerable<FileSystemMetadata> files)
        {
            // File with empty fullname will be sorted out here.
            var audiobookFileInfos = files
                .Select(i => _audioBookResolver.Resolve(i.FullName))
                .OfType<AudioBookFileInfo>();

            var stackResult = StackResolver.ResolveAudioBooks(audiobookFileInfos);

            foreach (var stack in stackResult)
            {
                var stackFiles = stack.Files
                    .Select(i => _audioBookResolver.Resolve(i))
                    .OfType<AudioBookFileInfo>()
                    .ToList();

                stackFiles.Sort();

                var nameParserResult = new AudioBookNameParser(_options).Parse(stack.Name);

                FindExtraAndAlternativeFiles(ref stackFiles, out var extras, out var alternativeVersions, nameParserResult);

                var info = new AudioBookInfo(
                    nameParserResult.Name,
                    nameParserResult.Year,
                    stackFiles,
                    extras,
                    alternativeVersions);

                yield return info;
            }
        }

        private void FindExtraAndAlternativeFiles(ref List<AudioBookFileInfo> stackFiles, out List<AudioBookFileInfo> extras, out List<AudioBookFileInfo> alternativeVersions, AudioBookNameParserResult nameParserResult)
        {
            extras = new List<AudioBookFileInfo>();
            alternativeVersions = new List<AudioBookFileInfo>();

            var haveChaptersOrPages = stackFiles.Any(x => x.ChapterNumber is not null || x.PartNumber is not null);
            var groupedBy = stackFiles.GroupBy(file => new { file.ChapterNumber, file.PartNumber });
            var nameWithReplacedDots = nameParserResult.Name.Replace(' ', '.');

            foreach (var group in groupedBy)
            {
                if (group.Key.ChapterNumber is null && group.Key.PartNumber is null)
                {
                    if (group.Count() > 1 || haveChaptersOrPages)
                    {
                        var classified = ClassifyUnnumberedFiles(group, nameParserResult.Name, nameWithReplacedDots);
                        var ex = classified.Extras;
                        var alt = classified.Alternatives;

                        stackFiles = MoveExtras(ex, stackFiles, extras);

                        stackFiles = MoveAlternatives(alt, stackFiles, alternativeVersions, nameParserResult.Name);
                    }
                }
                else if (group.Count() > 1)
                {
                    stackFiles = RemoveSurplusVersions(group, stackFiles, alternativeVersions);
                }
            }
        }

        private static ClassifiedFiles ClassifyUnnumberedFiles(IEnumerable<AudioBookFileInfo> group, string parsedName, string nameWithReplacedDots)
        {
            List<AudioBookFileInfo>? ex = null;
            List<AudioBookFileInfo>? alt = null;

            foreach (var audioFile in group)
            {
                var name = Path.GetFileNameWithoutExtension(audioFile.Path.AsSpan());
                if (IsAlternativeName(name, parsedName, nameWithReplacedDots))
                {
                    (alt ??= new()).Add(audioFile);
                }
                else
                {
                    (ex ??= new()).Add(audioFile);
                }
            }

            return new ClassifiedFiles(ex, alt);
        }

        private static bool IsAlternativeName(ReadOnlySpan<char> name, string parsedName, string nameWithReplacedDots)
        {
            return name.Equals("audiobook", StringComparison.OrdinalIgnoreCase)
                || name.Contains(parsedName, StringComparison.OrdinalIgnoreCase)
                || name.Contains(nameWithReplacedDots, StringComparison.OrdinalIgnoreCase);
        }

        private static List<AudioBookFileInfo> MoveExtras(List<AudioBookFileInfo>? ex, List<AudioBookFileInfo> stackFiles, List<AudioBookFileInfo> extras)
        {
            if (ex is not null)
            {
                var extra = ex
                    .OrderBy(x => x.Container)
                    .ThenBy(x => x.Path)
                    .ToList();

                stackFiles = stackFiles.Except(extra).ToList();
                extras.AddRange(extra);
            }

            return stackFiles;
        }

        private List<AudioBookFileInfo> MoveAlternatives(List<AudioBookFileInfo>? alt, List<AudioBookFileInfo> stackFiles, List<AudioBookFileInfo> alternativeVersions, string name)
        {
            if (alt is not null)
            {
                var alternatives = alt
                    .OrderBy(x => x.Container)
                    .ThenBy(x => x.Path)
                    .ToList();

                var main = FindMainAudioBookFile(alternatives, name);
                alternatives.Remove(main);
                stackFiles = stackFiles.Except(alternatives).ToList();
                alternativeVersions.AddRange(alternatives);
            }

            return stackFiles;
        }

        private static List<AudioBookFileInfo> RemoveSurplusVersions(IEnumerable<AudioBookFileInfo> group, List<AudioBookFileInfo> stackFiles, List<AudioBookFileInfo> alternativeVersions)
        {
            var alternatives = group
                .OrderBy(x => x.Container)
                .ThenBy(x => x.Path)
                .Skip(1)
                .ToList();

            stackFiles = stackFiles.Except(alternatives).ToList();
            alternativeVersions.AddRange(alternatives);

            return stackFiles;
        }

        private AudioBookFileInfo FindMainAudioBookFile(List<AudioBookFileInfo> files, string name)
        {
            var main = files.Find(x => Path.GetFileNameWithoutExtension(x.Path).Equals(name, StringComparison.OrdinalIgnoreCase));
            main ??= files.FirstOrDefault(x => Path.GetFileNameWithoutExtension(x.Path).Equals("audiobook", StringComparison.OrdinalIgnoreCase));
            main ??= files.OrderBy(x => x.Container)
                .ThenBy(x => x.Path)
                .First();

            return main;
        }

        private readonly record struct ClassifiedFiles(List<AudioBookFileInfo>? Extras, List<AudioBookFileInfo>? Alternatives);
    }
}
